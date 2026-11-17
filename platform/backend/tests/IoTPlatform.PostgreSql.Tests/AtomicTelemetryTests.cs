using System.Text.Json;
using IoTPlatform.Adapters.PostgreSql;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace IoTPlatform.PostgreSql.Tests;

public sealed class AtomicTelemetryTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Cancellation_after_all_writes_rolls_back_history_state_identity_and_outbox_then_the_same_message_can_retry()
    {
        var original = Environment.GetEnvironmentVariable("IOT_TEST_POSTGRES_CONNECTION_STRING");
        Assert.False(string.IsNullOrWhiteSpace(original));
        var database = "iot_atomic_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin)) await create.ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(original) { Database = database }.ToString();
        try
        {
            var options = new PostgreSqlOptions(connection); await new DatabaseMigrator(options).ApplyAsync();
            var services = new ServiceCollection();
            services.AddPostgreSqlPersistence(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:PlatformDatabase"] = connection }).Build());
            await using var provider = services.BuildServiceProvider(true); await using var scope = provider.CreateAsyncScope();
            var s = scope.ServiceProvider; var now = DateTimeOffset.UtcNow; var tenant = Guid.NewGuid(); var profile = Guid.NewGuid(); var device = Guid.NewGuid();
            await s.GetRequiredService<ITenantAccessStore>().CreateTenantWithOwnerAsync(Tenant.Create(tenant, "Atomic telemetry", now), TenantMembership.Create(tenant, "owner", TenantRole.Owner, now));
            await s.GetRequiredService<IProductProfileStore>().AddAsync(ProductProfile.CreateDraft(profile, profile, tenant, "Sensor", "Test", "T1", 1, "mqtt.normalized", "1.x", "{}", "{}",
                [PointDefinition.Create("value", "Value", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Push)], [], [], null, "1.x", now).Publish(now));
            await s.GetRequiredService<IDeviceStore>().AddAsync(Device.Register(device, tenant, profile, null, "Sensor", Guid.NewGuid().ToString(), DeviceKind.Device, "{}", "{}", now));
            var dedup = s.GetRequiredService<IMessageDeduplicationStore>(); var latest = s.GetRequiredService<ILatestDeviceStateStore>();
            var shadows = s.GetRequiredService<IDeviceShadowStore>(); var history = s.GetRequiredService<ITelemetryTimeSeriesStore>();
            var observations = s.GetRequiredService<ITelemetryObservationStore>(); var outbox = new TelemetryOutboxObserver(observations, TimeProvider.System);
            var uow = s.GetRequiredService<ITelemetryWriteUnitOfWork>();
            var message = new DeviceMessageEnvelope("1.0", Guid.NewGuid().ToString("N"), tenant, device, null, profile, 1,
                DeviceMessageKind.State, DeviceMessageSource.Driver, now, now, 1, TelemetryQuality.Good, "atomic",
                new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(42) });
            using var cancel = new CancellationTokenSource();
            var failing = new TelemetryIngestionService(dedup, latest, shadows, history, s.GetRequiredService<IDeviceEventStore>(), TimeProvider.System,
                new NullPlatformRealtimePublisher(), new CancelAfterPersistingOutbox(outbox, cancel), uow);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await failing.IngestAsync(message, cancel.Token));
            Assert.Empty(await latest.GetAsync(tenant, device)); Assert.Null(await shadows.FindAsync(tenant, device));
            Assert.Empty((await history.QueryAsync(new(tenant, device, "value", now.AddMinutes(-1), now.AddMinutes(1), 10))).Items);
            Assert.Empty(await observations.ClaimDueAsync(now.AddMinutes(1), 10));
            Assert.True(await dedup.TryAcceptAsync(tenant, message.MessageId, now.AddDays(1))); await dedup.ReleaseAsync(tenant, message.MessageId);
            var working = new TelemetryIngestionService(dedup, latest, shadows, history, s.GetRequiredService<IDeviceEventStore>(), TimeProvider.System,
                new NullPlatformRealtimePublisher(), outbox, uow);
            Assert.False((await working.IngestAsync(message)).Duplicate);
            Assert.True((await working.IngestAsync(message)).Duplicate);
            Assert.Equal(42, Assert.Single(await latest.GetAsync(tenant, device)).Value.GetInt32());
            Assert.Single((await history.QueryAsync(new(tenant, device, "value", now.AddMinutes(-1), now.AddMinutes(1), 10))).Items);
            Assert.Single(await observations.ClaimDueAsync(now.AddMinutes(1), 10));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed class CancelAfterPersistingOutbox(TelemetryOutboxObserver inner, CancellationTokenSource cancel) : ITelemetryMessageObserver
    {
        public async ValueTask OnAcceptedAsync(DeviceMessageEnvelope message, IngestionReceipt receipt, CancellationToken ct = default)
        { await inner.OnAcceptedAsync(message, receipt, ct); cancel.Cancel(); throw new OperationCanceledException(ct); }
    }
}
