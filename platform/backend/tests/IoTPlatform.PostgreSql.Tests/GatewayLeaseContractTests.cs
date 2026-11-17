using System.Text.Json;
using IoTPlatform.Adapters.PostgreSql;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace IoTPlatform.PostgreSql.Tests;

public sealed class GatewayLeaseContractTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Shared_database_fences_competing_gateways_filters_before_limit_and_preserves_point_metadata()
    {
        var original = Environment.GetEnvironmentVariable("IOT_TEST_POSTGRES_CONNECTION_STRING"); Assert.False(string.IsNullOrWhiteSpace(original));
        var database = "iot_lease_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin)) await create.ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(original) { Database = database }.ToString();
        try
        {
            var options = new PostgreSqlOptions(connection); await new DatabaseMigrator(options).ApplyAsync();
            var services = new ServiceCollection(); services.AddPostgreSqlPersistence(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:PlatformDatabase"] = connection }).Build());
            await using var provider = services.BuildServiceProvider(true); await using var scope = provider.CreateAsyncScope(); var s = scope.ServiceProvider;
            var tenant = Guid.NewGuid(); var device = Guid.NewGuid(); var foreign = Guid.NewGuid(); var profileId = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
            await s.GetRequiredService<ITenantAccessStore>().CreateTenantWithOwnerAsync(Tenant.Create(tenant, "Lease", now), TenantMembership.Create(tenant, "owner", TenantRole.Owner, now));
            var profile = ProductProfile.CreateDraft(profileId, profileId, tenant, "Sensor", "Test", "T1", 1, "core.modbus-tcp", "1.x", "{}", "{}",
                [PointDefinition.Create("healthy", "Healthy", CapabilityDataType.Integer, PointAccessMode.Read), PointDefinition.Create("bad", "Bad", CapabilityDataType.Integer, PointAccessMode.Read)], [], [], null, "1.x", now).Publish(now);
            await s.GetRequiredService<IProductProfileStore>().AddAsync(profile);
            foreach (var id in new[] { device, foreign }) await s.GetRequiredService<IDeviceStore>().AddAsync(Device.Register(id, tenant, profileId, null, "Sensor", id.ToString("N"), DeviceKind.Device, "{}", "{}", now));
            var ownership = new GatewayOwnershipService(s.GetRequiredService<IPlatformDocumentStore>(), TimeProvider.System, s.GetRequiredService<IExecutionLeaseClock>());
            await ownership.SetAuthorizationAsync(tenant, "same-gateway-id", true); await ownership.AssignAsync(tenant, device, "same-gateway-id", 0);
            async Task<GatewayExecutionLease?> Compete(string session)
            {
                await using var other = provider.CreateAsyncScope(); var p = other.ServiceProvider;
                return await new GatewayOwnershipService(p.GetRequiredService<IPlatformDocumentStore>(), TimeProvider.System, p.GetRequiredService<IExecutionLeaseClock>())
                    .AcquireAsync(tenant, device, new("same-gateway-id", session, TimeSpan.FromMinutes(5)));
            }
            var competitors = await Task.WhenAll(Compete("one"), Compete("two"));
            var winner = Assert.Single(competitors, lease => lease is not null)!;
            Assert.True(await ownership.ValidateAsync(winner));
            var commandStore = s.GetRequiredService<ICommandStore>();
            var definition = FunctionDefinition.Create("test.write", "Write", "{}", CommandRiskLevel.Low, "device", 1000, OfflineCommandPolicy.Reject, true, false, CommandSuccessCriterion.StateConfirmed);
            for (var index = 0; index < 101; index++) await commandStore.AddAsync(DeviceCommand.Create(Guid.NewGuid(), tenant, foreign, profileId, definition, JsonSerializer.SerializeToElement(new { }), $"foreign-{index:D8}", "foreign", now.AddSeconds(-1), null));
            var own = DeviceCommand.Create(Guid.NewGuid(), tenant, device, profileId, definition, JsonSerializer.SerializeToElement(new { }), "own-command-01", "own", now, null);
            await commandStore.AddAsync(own);
            Assert.Equal(own.Id, Assert.Single(await commandStore.ListDispatchableForDevicesAsync(now, 1, new HashSet<Guid> { device })).Id);
            var message = new DeviceMessageEnvelope("1.0", "mixed-native", tenant, device, null, profileId, 1, DeviceMessageKind.Telemetry, DeviceMessageSource.Driver, now, now, null, TelemetryQuality.Bad,
                "native", new Dictionary<string, JsonElement> { ["healthy"] = JsonSerializer.SerializeToElement(23), ["bad"] = JsonSerializer.SerializeToElement(0) })
            { PointMetadata = new Dictionary<string, DevicePointMetadata> { ["healthy"] = new(now.AddSeconds(-5), TelemetryQuality.Good), ["bad"] = new(now, TelemetryQuality.Bad) } };
            var ingestion = new TelemetryIngestionService(s.GetRequiredService<IMessageDeduplicationStore>(), s.GetRequiredService<ILatestDeviceStateStore>(), s.GetRequiredService<IDeviceShadowStore>(),
                s.GetRequiredService<ITelemetryTimeSeriesStore>(), s.GetRequiredService<IDeviceEventStore>(), TimeProvider.System, new NullPlatformRealtimePublisher(),
                new TelemetryOutboxObserver(s.GetRequiredService<ITelemetryObservationStore>(), TimeProvider.System), s.GetRequiredService<ITelemetryWriteUnitOfWork>());
            await ingestion.IngestAsync(message);
            var values = await s.GetRequiredService<ILatestDeviceStateStore>().GetAsync(tenant, device);
            Assert.Equal(TelemetryQuality.Good, values.Single(p => p.PointId == "healthy").Quality);
            Assert.Equal(now.AddSeconds(-5).ToUnixTimeMilliseconds(), values.Single(p => p.PointId == "healthy").ObservedAt.ToUnixTimeMilliseconds());
            // Positive desired versions must update, and a stale desired snapshot cannot erase a newer report.
            var shadowStore = s.GetRequiredService<IDeviceShadowStore>();
            var shadows = new DeviceShadowService(shadowStore, TimeProvider.System);
            var desired = await shadows.SetDesiredAsync(tenant, device, 0, new Dictionary<string, JsonElement> { ["healthy"] = JsonSerializer.SerializeToElement(24) });
            await shadowStore.UpsertAsync(desired with { Reported = new Dictionary<string, JsonElement> { ["healthy"] = JsonSerializer.SerializeToElement(23) }, ReportedVersion = 1 }, 1);
            await shadowStore.UpsertAsync(desired with { Desired = new Dictionary<string, JsonElement> { ["healthy"] = JsonSerializer.SerializeToElement(25) }, DesiredVersion = 2 }, 1);
            var updatedShadow = (await shadowStore.FindAsync(tenant, device))!;
            Assert.Equal(2, updatedShadow.DesiredVersion); Assert.Equal(23, updatedShadow.Reported["healthy"].GetInt32());
            var rolledBack = await shadows.SetDesiredAsync(tenant, device, 2, new Dictionary<string, JsonElement> { ["healthy"] = JsonSerializer.SerializeToElement(24) });
            Assert.Equal(3, rolledBack.DesiredVersion);
            var pending = Assert.Single(await s.GetRequiredService<ITelemetryObservationStore>().ClaimDueAsync(now.AddMinutes(1), 10));
            Assert.Equal(TelemetryQuality.Good, pending.Message.MetadataFor("healthy").Quality);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }
}
