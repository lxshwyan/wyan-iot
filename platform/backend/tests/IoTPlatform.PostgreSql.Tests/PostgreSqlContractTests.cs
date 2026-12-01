using IoTPlatform.Adapters.PostgreSql;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using System.Text.Json;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Solutions;
using IoTPlatform.Modules.Assets;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Video;
using IoTPlatform.Modules.Operations;
using IoTPlatform.BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace IoTPlatform.PostgreSql.Tests;

public sealed class PostgreSqlContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Migration_and_store_contracts_work_against_real_postgresql()
    {
        var connectionString = Environment.GetEnvironmentVariable("IOT_TEST_POSTGRES_CONNECTION_STRING");
        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "请通过 platform/scripts/test-postgres.sh 运行 PostgreSQL 集成测试。");

        await ResetDatabaseAsync(connectionString);
        var options = new PostgreSqlOptions(connectionString);
        var migrator = new DatabaseMigrator(options);

        var before = await migrator.CheckAsync();
        Assert.Equal(
            [
                "0001_initial",
                "0002_tenancy_and_audit",
                "0003_immutable_audit_events",
                "0004_profile_versions",
                "0005_device_lifecycle",
                "0006_profile_immutability",
                "0007_telemetry_state",
                "0008_commands",
                "0009_rules_alarms",
                "0010_integrations",
                "0011_batch_command_lookup",
                "0012_telemetry_observation_outbox",
                "0013_batch_idempotency",
                "0014_command_observation_outbox",
                "0015_fleet",
                "0016_maintenance",
                "0017_gateway_runtime",
                "0018_device_connection_mode",
                "0019_child_connection_inheritance",
                "0020_device_events",
                "0021_data_sinks",
                "0022_gateway_host_metrics",
                "0023_tenant_dashboards",
                "0024_identity_directory",
                "0025_solution_installations",
                "0026_idc_assets",
                "0027_device_diagnostics",
                "0028_device_commissioning",
                "0029_video_resources",
                "0030_operations_incidents",
                "0031_solution_packages",
                "0032_device_group_hierarchy",
                "0033_product_templates",
                "0034_rule_condition_timing",
                "0035_locations_and_visualizations",
                "0036_durable_operations",
                "0037_scene_alarm_origins",
                "0038_gateway_driver_updates",
                "0039_gateway_edge_buffer",
                "0040_calculated_telemetry",
                "0041_gateway_messaging",
            ],
            before.Pending);

        var firstRun = await migrator.ApplyAsync();
        Assert.Equal(
            [
                "0001_initial",
                "0002_tenancy_and_audit",
                "0003_immutable_audit_events",
                "0004_profile_versions",
                "0005_device_lifecycle",
                "0006_profile_immutability",
                "0007_telemetry_state",
                "0008_commands",
                "0009_rules_alarms",
                "0010_integrations",
                "0011_batch_command_lookup",
                "0012_telemetry_observation_outbox",
                "0013_batch_idempotency",
                "0014_command_observation_outbox",
                "0015_fleet",
                "0016_maintenance",
                "0017_gateway_runtime",
                "0018_device_connection_mode",
                "0019_child_connection_inheritance",
                "0020_device_events",
                "0021_data_sinks",
                "0022_gateway_host_metrics",
                "0023_tenant_dashboards",
                "0024_identity_directory",
                "0025_solution_installations",
                "0026_idc_assets",
                "0027_device_diagnostics",
                "0028_device_commissioning",
                "0029_video_resources",
                "0030_operations_incidents",
                "0031_solution_packages",
                "0032_device_group_hierarchy",
                "0033_product_templates",
                "0034_rule_condition_timing",
                "0035_locations_and_visualizations",
                "0036_durable_operations",
                "0037_scene_alarm_origins",
                "0038_gateway_driver_updates",
                "0039_gateway_edge_buffer",
                "0040_calculated_telemetry",
                "0041_gateway_messaging",
            ],
            firstRun.Applied);

        var secondRun = await migrator.ApplyAsync();
        Assert.Empty(secondRun.Applied);
        Assert.Empty((await migrator.CheckAsync()).Pending);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PlatformDatabase"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddPostgreSqlPersistence(configuration);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var products = scope.ServiceProvider.GetRequiredService<IProductProfileStore>();
        var devices = scope.ServiceProvider.GetRequiredService<IDeviceStore>();
        var credentials = scope.ServiceProvider.GetRequiredService<IDeviceCredentialStore>();
        var connections = scope.ServiceProvider.GetRequiredService<IDeviceConnectionStateStore>();
        var accessStore = scope.ServiceProvider.GetRequiredService<ITenantAccessStore>();
        var dashboardStore = scope.ServiceProvider.GetRequiredService<ITenantDashboardStore>();
        var auditStore = scope.ServiceProvider.GetRequiredService<IAuditStore>();
        var deduplication = scope.ServiceProvider.GetRequiredService<IMessageDeduplicationStore>();
        var latestState = scope.ServiceProvider.GetRequiredService<ILatestDeviceStateStore>();
        var shadows = scope.ServiceProvider.GetRequiredService<IDeviceShadowStore>();
        var timeSeries = scope.ServiceProvider.GetRequiredService<ITelemetryTimeSeriesStore>();
        var eventStore = scope.ServiceProvider.GetRequiredService<IDeviceEventStore>();
        var commandStore = scope.ServiceProvider.GetRequiredService<ICommandStore>();
        var batchStore = scope.ServiceProvider.GetRequiredService<IBatchCommandStore>();
        var ruleStore = scope.ServiceProvider.GetRequiredService<IRuleStore>();
        var ruleStateStore = scope.ServiceProvider.GetRequiredService<IRuleEvaluationStateStore>();
        var alarmStore = scope.ServiceProvider.GetRequiredService<IAlarmStore>();
        var apiClientStore = scope.ServiceProvider.GetRequiredService<IApiClientStore>();
        var tokenStore = scope.ServiceProvider.GetRequiredService<IApiAccessTokenStore>();
        var webhookStore = scope.ServiceProvider.GetRequiredService<IWebhookSubscriptionStore>();
        var deliveryStore = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryStore>();
        var dataSinkStore = scope.ServiceProvider.GetRequiredService<IDataSinkSubscriptionStore>();
        var dataSinkDeliveryStore = scope.ServiceProvider.GetRequiredService<IDataSinkDeliveryStore>();
        var observationStore = scope.ServiceProvider.GetRequiredService<ITelemetryObservationStore>();
        var commandObservationStore = scope.ServiceProvider.GetRequiredService<ICommandObservationStore>();
        var commandStateCommitter = scope.ServiceProvider.GetRequiredService<ICommandStateCommitter>();
        var fleetStore = scope.ServiceProvider.GetRequiredService<IFleetStore>();
        var maintenanceStore = scope.ServiceProvider.GetRequiredService<IMaintenanceStore>();
        var gatewayRuntimeStore = scope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>();
        var solutionStore = scope.ServiceProvider.GetRequiredService<ISolutionInstallationStore>();
        var solutionPackageStore = scope.ServiceProvider.GetRequiredService<ISolutionPackageStore>();
        var assetStore = scope.ServiceProvider.GetRequiredService<IAssetStore>();
        var diagnosticStore = scope.ServiceProvider.GetRequiredService<IDeviceDiagnosticStore>();
        var commissioningStore = scope.ServiceProvider.GetRequiredService<IDeviceCommissioningStore>();
        var videoStore = scope.ServiceProvider.GetRequiredService<IVideoStore>();
        var operationsStore = scope.ServiceProvider.GetRequiredService<IOperationsStore>();
        Assert.NotNull(fleetStore);
        Assert.NotNull(maintenanceStore);
        Assert.NotNull(gatewayRuntimeStore);
        Assert.NotNull(solutionStore);
        Assert.NotNull(solutionPackageStore);
        Assert.NotNull(assetStore);
        Assert.NotNull(diagnosticStore);
        Assert.NotNull(commissioningStore);
        Assert.NotNull(videoStore);
        Assert.NotNull(operationsStore);

        var tenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        await accessStore.CreateTenantWithOwnerAsync(
            Tenant.Create(tenantA, "Tenant A", Now),
            TenantMembership.Create(tenantA, "owner-a", TenantRole.Owner, Now));
        await accessStore.CreateTenantWithOwnerAsync(
            Tenant.Create(tenantB, "Tenant B", Now),
            TenantMembership.Create(tenantB, "owner-b", TenantRole.Owner, Now));
        Assert.Equal(2, (await accessStore.ListAllTenantsAsync()).Count);

        var videoResource = VideoResource.Create(
            Guid.NewGuid(), tenantA, "A 区摄像头", VideoResourceKind.Camera,
            null, null, "Test", "IPC-01", "CAM-001", Now);
        await videoStore.AddResourceAsync(videoResource);
        var videoChannel = VideoChannel.Create(
            Guid.NewGuid(), tenantA, videoResource.Id, "主码流", "CH-01", "media-01",
            "protected-value", "rtsp://camera.local/live", true, Now);
        await videoStore.AddChannelAsync(videoChannel);
        var readyChannel = videoChannel.MarkReady(Now.AddSeconds(1));
        await videoStore.UpdateChannelAsync(readyChannel, videoChannel.Revision);
        var recording = VideoRecording.Create(
            Guid.NewGuid(), tenantA, videoChannel.Id, Now.AddMinutes(-10), 60m, Now);
        await videoStore.UpsertRecordingsAsync([recording]);
        var grant = VideoPlaybackGrant.Create(
            Guid.NewGuid(), tenantA, videoChannel.Id, null, "owner-a", VideoPlaybackProtocol.Hls,
            VideoService.HashToken("video-contract-token"), Now, Now.AddMinutes(2));
        await videoStore.AddGrantAsync(grant);
        Assert.Single(await videoStore.ListResourcesAsync(tenantA));
        Assert.Empty(await videoStore.ListResourcesAsync(tenantB));
        Assert.Equal(VideoChannelStatus.Ready, (await videoStore.FindChannelAsync(tenantA, videoChannel.Id))?.Status);
        Assert.Single(await videoStore.ListRecordingsAsync(tenantA, videoChannel.Id));
        Assert.Equal(grant.Id, (await videoStore.FindGrantByTokenHashAsync(grant.TokenHash))?.Id);
        Assert.NotNull(await accessStore.FindMembershipAsync(tenantA, "owner-a"));
        await accessStore.UpsertMembershipAsync(
            TenantMembership.Create(tenantA, "operator-1", TenantRole.Operator, Now));
        Assert.NotNull(await accessStore.FindMembershipAsync(tenantA, "operator-1"));
        Assert.Equal(2, (await accessStore.ListMembershipsAsync(tenantA)).Count);
        var resourceGrant = ResourceGrant.Create(
            Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444"),
            tenantA,
            "operator-1",
            "device",
            null,
            "devices.read",
            GrantEffect.Allow,
            Now);
        await accessStore.AddGrantAsync(resourceGrant);
        Assert.Single(await accessStore.ListAllGrantsAsync(tenantA));
        Assert.True(await accessStore.RemoveGrantAsync(tenantA, resourceGrant.Id));
        Assert.Empty(await accessStore.ListAllGrantsAsync(tenantA));
        var dashboard = TenantDashboard.Create(
            Guid.NewGuid(), tenantA, "运行概览",
            [new DashboardWidget("devices", "device-metric", "设备", 0, 0, 3, 2, JsonSerializer.SerializeToElement(new { }))], Now);
        await dashboardStore.AddAsync(dashboard);
        var dashboardUpdated = dashboard.Replace(
            "IDC 运行概览",
            [new DashboardWidget("devices", "device-metric", "设备总数", 0, 0, 4, 2, JsonSerializer.SerializeToElement(new { }))],
            dashboard.Revision, Now.AddMinutes(1));
        Assert.True(await dashboardStore.TryUpdateAsync(dashboardUpdated, dashboard.Revision));
        Assert.Equal("IDC 运行概览", (await dashboardStore.FindAsync(tenantA))?.Name);
        var solutionPackage = SolutionPackageCatalog.GetRequired("idc-essentials");
        var solution = await solutionStore.GetOrCreateAsync(
            SolutionInstallation.Create(Guid.NewGuid(), tenantA, solutionPackage, Now));
        var solutionUpdated = solution.RecordResource(
            "dashboard.default", "dashboard", dashboard.Id, dashboard.Name, Now.AddMinutes(1));
        Assert.True(await solutionStore.TryUpdateAsync(solutionUpdated, solution.Revision));
        var loadedSolution = await solutionStore.FindAsync(tenantA, solutionPackage.PackageId, solutionPackage.Version);
        Assert.Equal(dashboard.Id, Assert.Single(loadedSolution!.Resources).ResourceId);
        var overlayDefinition = solutionPackage with
        {
            PackageId = "tenant-a-idc",
            Version = "1.0.0",
            Name = "Tenant A IDC",
        };
        var overlayArtifact = SolutionPackageArtifacts.Create(
            overlayDefinition,
            SolutionPackageKind.CustomerOverlay,
            solutionPackage.PackageId,
            solutionPackage.Version);
        var packageRegistration = new SolutionPackageRegistration(
            Guid.NewGuid(), tenantA, SolutionPackageKind.CustomerOverlay,
            solutionPackage.PackageId, solutionPackage.Version, overlayDefinition,
            overlayArtifact.DigestSha256, "owner-a", Now);
        var storedPackage = await solutionPackageStore.GetOrCreateAsync(packageRegistration);
        Assert.Equal(storedPackage.Id, (await solutionPackageStore.FindAsync(
            tenantA, overlayDefinition.PackageId, overlayDefinition.Version))?.Id);
        Assert.Empty(await solutionPackageStore.ListAsync(tenantB));
        var productA = CreatePublishedProfile(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            tenantA,
            "Model-A");
        var productB = CreatePublishedProfile(
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            tenantB,
            "Model-A");
        await products.AddAsync(productA);
        await products.AddAsync(productB);

        var immutableProfileError = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            $"UPDATE product_profiles SET name = 'Changed' WHERE id = '{productA.Id}';"));
        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState, immutableProfileError.SqlState);

        Assert.Single(await products.ListAsync(tenantA));
        Assert.Null(await products.FindAsync(tenantB, productA.Id));
        var duplicateProduct = ProductProfile.Create(
            Guid.NewGuid(),
            tenantA,
            "Duplicate",
            "VENDOR",
            "model-a",
            Now);
        var productError = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await products.AddAsync(duplicateProduct));
        Assert.Equal("product.profile_duplicate", productError.ErrorCode);

        var parent = Device.Create(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            tenantA,
            productA.Id,
            null,
            "报警主机",
            "panel-1",
            Now);
        var child = Device.Create(
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            tenantA,
            productA.Id,
            parent.Id,
            "回路 1",
            "loop-1",
            Now);
        await devices.AddAsync(parent);
        await devices.AddAsync(child);
        await VerifyPlatformConfigurationAsync(scope.ServiceProvider, tenantA, tenantB, parent.Id);
        var searchedDevices = await devices.SearchAsync(tenantA, new DeviceListFilter(Search: "PANEL-1"), 1, 10);
        Assert.Equal(parent.Id, Assert.Single(searchedDevices.Items).Id);
        Assert.Equal(1, searchedDevices.Total);
        Assert.Empty((await devices.SearchAsync(tenantB, new DeviceListFilter(Search: "PANEL-1"), 1, 10)).Items);
        Assert.Empty((await devices.SearchAsync(tenantA, new DeviceListFilter(DeviceIds: new HashSet<Guid>()), 1, 10)).Items);


        var diagnosticSession = DeviceDiagnosticSession.Create(
            Guid.NewGuid(), tenantA, parent.Id, "operator-1", 300, 10, Now);
        await diagnosticStore.AddAsync(
            diagnosticSession, DeviceDiagnosticService.TenantActiveSessionLimit);
        var duplicateDiagnostic = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await diagnosticStore.AddAsync(
                DeviceDiagnosticSession.Create(Guid.NewGuid(), tenantA, parent.Id, "operator-1", 300, 10, Now),
                DeviceDiagnosticService.TenantActiveSessionLimit));
        Assert.Equal("diagnostics.device_session_exists", duplicateDiagnostic.ErrorCode);
        var append = await diagnosticStore.AppendToActiveAsync(
            new DeviceDiagnosticCapture(
                Guid.NewGuid(), tenantA, parent.Id, DeviceDiagnosticOperationKind.Poll, "trace-pg-1",
                ["input.voltage"], new DiagnosticFrame("hex", "0102", 2, false, new string('a', 64)),
                null, "{\"input.voltage\":220}", "{\"input.voltage\":220}",
                2.5, true, null, null, Now),
            Now);
        Assert.Equal(DiagnosticAppendOutcome.Appended, append);
        Assert.Single(await diagnosticStore.ListActiveTargetsAsync(Now));
        Assert.Null(await diagnosticStore.FindAsync(tenantB, diagnosticSession.Id, Now));
        var diagnosticTrace = Assert.Single(await diagnosticStore.ListTracesAsync(tenantA, diagnosticSession.Id, Now));
        Assert.Equal("trace-pg-1", diagnosticTrace.CorrelationId);
        Assert.Equal("0102", diagnosticTrace.RequestFrame?.Content);
        var stoppedDiagnostic = await diagnosticStore.StopAsync(tenantA, diagnosticSession.Id, Now.AddMinutes(1));
        Assert.Equal(DeviceDiagnosticSessionStatus.Stopped, stoppedDiagnostic.Status);
        Assert.Empty(await diagnosticStore.ListActiveTargetsAsync(Now.AddMinutes(1)));

        var commissioningRun = DeviceCommissioningRun.Create(
            Guid.NewGuid(), tenantA, parent.Id, "operator-1", "gateway-pg",
            ["input.voltage"], null, 180, Now);
        await commissioningStore.AddAsync(
            commissioningRun, DeviceCommissioningService.TenantActiveRunLimit);
        var duplicateCommissioning = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await commissioningStore.AddAsync(
                DeviceCommissioningRun.Create(
                    Guid.NewGuid(), tenantA, parent.Id, "operator-1", "gateway-pg",
                    ["input.voltage"], null, 180, Now),
                DeviceCommissioningService.TenantActiveRunLimit));
        Assert.Equal("commissioning.device_run_exists", duplicateCommissioning.ErrorCode);
        var claimedCommissioning = await commissioningStore.TryClaimNextAsync("gateway-pg", Now);
        Assert.NotNull(claimedCommissioning);
        claimedCommissioning = claimedCommissioning!.StartStage(
            DeviceCommissioningStageKind.ConfigurationPrecheck, Now);
        claimedCommissioning = await commissioningStore.SaveAsync(claimedCommissioning, "gateway-pg");
        claimedCommissioning = claimedCommissioning.PassStage(
            DeviceCommissioningStageKind.ConfigurationPrecheck, Now.AddSeconds(1), "配置通过");
        claimedCommissioning = await commissioningStore.SaveAsync(claimedCommissioning, "gateway-pg");
        Assert.Equal(DeviceCommissioningStageStatus.Passed, claimedCommissioning.Stages[0].Status);
        var cancellationRequested = await commissioningStore.RequestCancellationAsync(
            tenantA, commissioningRun.Id, Now.AddSeconds(2));
        Assert.True(cancellationRequested.CancellationRequested);

        var assetService = new AssetService(assetStore, new SystemIdGenerator(), TimeProvider.System);
        var site = await assetService.CreateNodeAsync(
            tenantA, 0, null, AssetNodeKind.Site, "SITE-A", "A site", null, null);
        var room = await assetService.CreateNodeAsync(
            tenantA, 1, site.Id, AssetNodeKind.Room, "ROOM-101", "Room 101", null, null);
        var rack = await assetService.CreateNodeAsync(
            tenantA, 2, room.Id, AssetNodeKind.Rack, "RACK-A01", "Rack A01", null, 42);
        await assetService.PlaceDeviceAsync(tenantA, parent.Id, 3, rack.Id, 10, 2);
        var rackConflict = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await assetService.PlaceDeviceAsync(tenantA, child.Id, 4, rack.Id, 11, 1));
        Assert.Equal("assets.rack_position_conflict", rackConflict.ErrorCode);

        var importPlan = await assetService.PreviewImportAsync(
            tenantA,
            new AssetImportPackage(
                "1.0",
                [new AssetImportNodeRequest("Site", "SITE-B", "B site", null, null, null)],
                [new AssetImportPlacementRequest(child.ExternalId, "SITE-B", null, null)]),
            new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { [child.ExternalId] = child.Id });
        Assert.NotNull(await assetStore.FindImportPlanAsync(tenantA, importPlan.Id));
        var completedImport = await assetService.CommitImportAsync(tenantA, importPlan.Id);
        Assert.Equal(AssetImportPlanStatus.Completed, completedImport.Status);
        var assetSnapshot = await assetService.LoadAsync(tenantA);
        Assert.Equal(5, assetSnapshot.Revision);
        Assert.Equal(4, assetSnapshot.Nodes.Count);
        Assert.Equal(2, assetSnapshot.Placements.Count);

        var issued = DeviceCredential.Issue(
            Guid.NewGuid(),
            tenantA,
            parent.Id,
            DeviceCredentialType.ApiToken,
            "primary",
            Now.AddDays(30),
            Now);
        await credentials.AddAsync(issued.Credential);
        Assert.True(issued.Credential.Verify(issued.Secret));
        Assert.Single(await credentials.ListAsync(tenantA, parent.Id));

        var connectionState = DeviceConnectionState.Create(tenantA, parent.Id, Now)
            .MarkOnline("session-1", Now, Now);
        await connections.UpsertAsync(connectionState);
        Assert.Equal(
            DeviceConnectivity.Online,
            (await connections.FindAsync(tenantA, parent.Id))?.Connectivity);
        var listedConnection = Assert.Single(await connections.ListAsync(tenantA));
        Assert.Equal(parent.Id, listedConnection.DeviceId);
        Assert.Equal(DeviceConnectivity.Online, listedConnection.Connectivity);

        Assert.Equal(2, (await devices.ListAsync(tenantA)).Count);
        Assert.Null(await devices.FindAsync(tenantB, parent.Id));
        Assert.Equal(
            DeviceConnectionMode.PlatformAuthenticated,
            (await devices.FindAsync(tenantA, child.Id))?.ConnectionMode);
        var duplicateDevice = Device.Create(
            Guid.NewGuid(),
            tenantA,
            productA.Id,
            null,
            "重复设备",
            "PANEL-1",
            Now);
        var deviceError = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await devices.AddAsync(duplicateDevice));
        Assert.Equal("device.external_id_duplicate", deviceError.ErrorCode);

        var draftProfile = ProductProfile.Create(
            Guid.NewGuid(),
            tenantA,
            "Draft sensor",
            "Vendor",
            "Draft-A",
            Now);
        await products.AddAsync(draftProfile);
        var draftDevice = Device.Create(
            Guid.NewGuid(),
            tenantA,
            draftProfile.Id,
            null,
            "Draft device",
            "draft-device",
            Now);
        var draftProfileError = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await devices.AddAsync(draftDevice));
        Assert.Equal("device.profile_not_published", draftProfileError.ErrorCode);

        var crossTenantChild = Device.Create(
            Guid.NewGuid(),
            tenantB,
            productB.Id,
            parent.Id,
            "跨租户回路",
            "loop-cross-tenant",
            Now);
        var parentError = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await devices.AddAsync(crossTenantChild));
        Assert.Equal("device.parent_not_found", parentError.ErrorCode);

        Assert.True(await deduplication.TryAcceptAsync(tenantA, "telemetry-1", Now.AddDays(1)));
        Assert.False(await deduplication.TryAcceptAsync(tenantA, "telemetry-1", Now.AddDays(1)));
        await deduplication.ReleaseAsync(tenantA, "telemetry-1");
        Assert.True(await deduplication.TryAcceptAsync(tenantA, "telemetry-1", Now.AddDays(1)));
        var latest = new LatestPointValue(
            tenantA, parent.Id, "input.voltage", JsonSerializer.SerializeToElement(220.5), Now, Now, 2,
            TelemetryQuality.Good, DeviceMessageSource.Simulator, "telemetry-2");
        Assert.True(await latestState.ApplyAsync(latest));
        Assert.False(await latestState.ApplyAsync(latest with { Sequence = 1, MessageId = "telemetry-1" }));
        Assert.Equal(220.5, Assert.Single(await latestState.GetAsync(tenantA, parent.Id)).Value.GetDouble());
        var shadow = new DeviceShadow(
            tenantA, parent.Id,
            new Dictionary<string, JsonElement> { ["setpoint"] = JsonSerializer.SerializeToElement(220) }, 1,
            new Dictionary<string, JsonElement> { ["input.voltage"] = JsonSerializer.SerializeToElement(220.5) }, 2,
            Now);
        await shadows.UpsertAsync(shadow, 0);
        Assert.Equal(1, (await shadows.FindAsync(tenantA, parent.Id))?.DesiredVersion);
        var sample = new TelemetryPointSample(
            "telemetry-2", tenantA, parent.Id, null, productA.Id, 1, "input.voltage",
            JsonSerializer.SerializeToElement(220.5), Now, Now, 2, TelemetryQuality.Good,
            DeviceMessageSource.Simulator, "trace-telemetry", false);
        await timeSeries.WriteBatchAsync([sample]);
        var history = await timeSeries.QueryAsync(new TelemetryHistoryQuery(tenantA, parent.Id, "input.voltage", Now.AddMinutes(-1), Now.AddMinutes(1), 10));
        Assert.Equal(220.5, Assert.Single(history.Items).Value.GetDouble());
        var aggregate = Assert.Single(await timeSeries.AggregateAsync(
            new TelemetryHistoryQuery(tenantA, parent.Id, "input.voltage", Now.AddMinutes(-1), Now.AddMinutes(1), 10),
            TimeSpan.FromMinutes(1)));
        Assert.Equal(220.5, aggregate.Average);
        var counterSamples = new[] { 100d, 105d, 2d, 7d }.Select((value, i) => sample with
        {
            MessageId = "counter-" + i,
            PointId = "energy.counter",
            Value = JsonSerializer.SerializeToElement(value),
            ObservedAt = Now.AddSeconds(i),
            ReceivedAt = Now.AddSeconds(i),
            Source = DeviceMessageSource.Calculation
        }).ToArray();
        await timeSeries.WriteBatchAsync(counterSamples);
        var counter = await timeSeries.CounterAsync(new(tenantA, parent.Id, "energy.counter", Now.AddSeconds(-1), Now.AddMinutes(1), 1, ProfileId: productA.Id), true);
        Assert.Equal(12, counter.Delta); Assert.Equal(1, counter.Resets); Assert.Equal(4, counter.Samples);
        Assert.True(await latestState.ApplyAsync(latest with { PointId = "calculated.value", Source = DeviceMessageSource.Calculation }));
        var deviceEvent = new DeviceEvent(
            "event-1", tenantA, parent.Id, null, productA.Id, productA.Version, "door.forced",
            JsonSerializer.SerializeToElement(new { zone = 1, open = true }), Now, Now, 3,
            TelemetryQuality.Good, DeviceMessageSource.Gateway, "trace-event");
        await eventStore.WriteBatchAsync([deviceEvent]);
        var eventPage = await eventStore.QueryAsync(new DeviceEventQuery(
            tenantA, parent.Id, "door.forced", Now.AddMinutes(-1), Now.AddMinutes(1), 10));
        Assert.Equal("door.forced", Assert.Single(eventPage.Items).EventType);
        Assert.Equal(1, Assert.Single(eventPage.Items).Payload.GetProperty("zone").GetInt32());

        var definition = FunctionDefinition.Create(
            "door.open", "Open", "{}", CommandRiskLevel.High, "device", 5_000,
            OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "door.state == open");
        var deviceCommand = DeviceCommand.Create(
            Guid.NewGuid(), tenantA, parent.Id, productA.Id, definition,
            JsonDocument.Parse("{}").RootElement.Clone(), "postgres-command-0001", "trace-command", Now, Now.AddSeconds(5));
        await commandStore.AddAsync(deviceCommand);
        Assert.Equal(deviceCommand.Id, (await commandStore.FindByIdempotencyAsync(tenantA, deviceCommand.IdempotencyKey))?.Id);
        var dispatching = deviceCommand.BeginDispatch(Now.AddMilliseconds(1));
        Assert.True(await commandStore.TryUpdateAsync(dispatching, deviceCommand.Revision));
        Assert.Empty(await commandStore.ListDispatchableAsync(Now, 10));
        var completedCommand = dispatching.ApplyResult(
            new CommandTransportResult(true, true, true, new Dictionary<string, JsonElement>()),
            Now.AddMilliseconds(2));
        Assert.True(await commandStateCommitter.TryCommitAsync(completedCommand, dispatching.Revision));
        var claimedCommandObservation = Assert.Single(await commandObservationStore.ClaimDueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 10));
        Assert.Equal(completedCommand.Id, claimedCommandObservation.Command.Id);
        Assert.Equal(DeviceCommandStatus.Succeeded, claimedCommandObservation.Command.Status);
        Assert.True(await commandObservationStore.TryUpdateAsync(
            claimedCommandObservation with
            {
                Status = CommandObservationStatus.Processed,
                ProcessedAt = Now,
                Revision = claimedCommandObservation.Revision + 1,
            },
            claimedCommandObservation.Revision));
        var batchTask = new BatchCommandTask(Guid.NewGuid(), tenantA, "door.open", 4, [deviceCommand.Id], Now, false, null);
        await batchStore.AddAsync(batchTask);
        Assert.Equal(deviceCommand.Id, Assert.Single((await batchStore.FindAsync(tenantA, batchTask.Id))!.CommandIds));
        var historyStore = scope.ServiceProvider.GetRequiredService<ICommandHistoryStore>();
        var query = new CommandHistoryQuery(tenantA, false, parent.Id, productA.Id, Now, Now, "Succeeded",
            parent.ExternalId, new HashSet<Guid>(), new HashSet<Guid>(), 1, 10);
        var commandsPage = await historyStore.QueryAsync(query, default);
        Assert.Equal(deviceCommand.Id, Assert.Single(commandsPage.Items).Id);
        Assert.Equal(1, commandsPage.Succeeded);
        var batchPage = await historyStore.QueryAsync(query with { Batches = true, Status = "Completed" }, default);
        Assert.Equal(batchTask.Id, Assert.Single(batchPage.Items).Id);
        Assert.Equal(1, batchPage.Total);
        var emptyPage = await historyStore.QueryAsync(query with { Page = 2 }, default);
        Assert.Empty(emptyPage.Items);
        Assert.Equal(1, emptyPage.Total);
        Assert.Empty((await historyStore.QueryAsync(query with { Batches = true, Status = "", DeniedDevices = new HashSet<Guid> { parent.Id } }, default)).Items);
        Assert.Contains(parent.Id, await latestState.GetReportedDevicesAsync(tenantA, new HashSet<Guid> { parent.Id }, default));
        Assert.Equal(batchTask.Id, (await batchStore.FindContainingCommandAsync(tenantA, deviceCommand.Id))?.Id);

        var rule = AutomationRule.CreateDraft(
            Guid.NewGuid(), tenantA, "High input voltage", "voltage.high", AlarmSeverity.Critical,
            RuleCondition.Create(parent.Id, "input.voltage", RuleComparison.GreaterThan, 240, 2), 30, 10, null, Now).Publish(Now);
        await ruleStore.AddAsync(rule);
        Assert.Equal(rule.Id, Assert.Single(await ruleStore.ListPublishedAsync(tenantA)).Id);
        var legacyRule = AutomationRule.CreateDraft(Guid.NewGuid(), tenantA, "Legacy condition", "voltage.legacy", AlarmSeverity.Warning,
            RuleCondition.Create(parent.Id, "input.voltage", RuleComparison.GreaterThan, 240, 1), 30, 10, null, Now);
        await ruleStore.AddAsync(legacyRule);
        await using (var legacyConnection = new NpgsqlConnection(connectionString))
        {
            await legacyConnection.OpenAsync();
            await using var legacyCommand = new NpgsqlCommand("UPDATE automation_rules SET condition_json=$1,status=2,published_at=$2 WHERE id=$3;", legacyConnection);
            legacyCommand.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(new { DeviceId = parent.Id, PointId = "input.voltage", Operator = 1, Threshold = 240, RequiredSamples = 1 }) });
            legacyCommand.Parameters.AddWithValue(Now);
            legacyCommand.Parameters.AddWithValue(legacyRule.Id);
            await legacyCommand.ExecuteNonQueryAsync();
        }
        var legacyPublished = await ruleStore.FindAsync(tenantA, legacyRule.Id) ?? throw new InvalidOperationException();
        Assert.Equal(300, legacyPublished.Condition.MaximumSampleGapSeconds);
        await ruleStore.UpdateAsync(legacyPublished.Deprecate());
        Assert.Equal(RuleStatus.Deprecated, (await ruleStore.FindAsync(tenantA, legacyRule.Id))?.Status);

        var ruleState = new RuleEvaluationState(rule.Id, parent.Id, 1, null, Now, 0, "rule-message-1", 1, Now, Now);
        await ruleStateStore.UpsertAsync(ruleState, 0);
        Assert.Equal(1, (await ruleStateStore.FindAsync(rule.Id, parent.Id))?.Revision);
        Assert.Equal(Now, (await ruleStateStore.FindAsync(rule.Id, parent.Id))?.MatchStartedAt);
        Assert.Equal(Now, (await ruleStateStore.FindAsync(rule.Id, parent.Id))?.LastSampleAt);
        var nextRuleState = ruleState with { ConsecutiveMatches = 2, LastCorrelationId = "rule-message-2", Revision = 2 };
        await ruleStateStore.UpsertAsync(nextRuleState, 1);
        Assert.Equal(2, (await ruleStateStore.FindAsync(rule.Id, parent.Id))?.Revision);
        var staleRuleState = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await ruleStateStore.UpsertAsync(nextRuleState with { Revision = 3 }, 1));
        Assert.Equal("rule.state_revision_conflict", staleRuleState.ErrorCode);
        var alarm = new Alarm(
            Guid.NewGuid(), tenantA, rule.Id, parent.Id, "voltage.high", AlarmSeverity.Critical,
            AlarmStatus.Active, "input.voltage > 240", "rule-message-2", 1, Now, Now,
            null, null, null, null);
        await alarmStore.UpsertAsync(alarm);
        Assert.Equal(1, (await alarmStore.QueryAsync(tenantA, new HashSet<Guid> { parent.Id }, true, 0, 10)).Total);
        Assert.Equal(0, (await alarmStore.QueryAsync(tenantA, new HashSet<Guid>(), true, 0, 10)).Total);
        Assert.Equal(0, (await alarmStore.QueryAsync(tenantA, null, true, 0, 10, filter: new(ExcludedIds: new HashSet<Guid> { alarm.Id }))).Total);
        Assert.Equal(alarm.Id, Assert.Single(await alarmStore.ListAsync(tenantA, AlarmStatus.Active, 10)).Id);
        var responder = ResponderGroup.Create(Guid.NewGuid(), tenantA, "一线响应", ["owner-a"], Now);
        await operationsStore.AddResponderGroupAsync(responder);
        var policy = AlarmEscalationPolicy.Create(
            Guid.NewGuid(), tenantA, "严重告警立即响应", OperationsSeverity.Critical,
            [EscalationStage.Create(1, responder.Id, 0)], true, Now);
        await operationsStore.AddPolicyAsync(policy);
        var incident = AlarmIncident.Create(
            Guid.NewGuid(), tenantA, alarm.Id, parent.Id, policy, OperationsSeverity.Critical,
            alarm.AlarmType, alarm.Message, alarm.CorrelationId, Now);
        Assert.True(await operationsStore.TryAddIncidentAsync(incident));
        Assert.False(await operationsStore.TryAddIncidentAsync(incident with { Id = Guid.NewGuid() }));
        var notification = OperationsNotification.Create(Guid.NewGuid(), incident, responder.Id, "owner-a", 1, Now);
        Assert.True(await operationsStore.TryAddNotificationAsync(notification));
        Assert.False(await operationsStore.TryAddNotificationAsync(notification with { Id = Guid.NewGuid() }));
        Assert.Equal(notification.Id, Assert.Single(await operationsStore.ListNotificationsAsync(tenantA, "owner-a", 10)).Id);
        var workOrder = WorkOrder.Create(
            Guid.NewGuid(), tenantA, alarm.Id, incident.Id, "WO-20261008-00000001",
            "处理电压告警", alarm.Message, WorkOrderPriority.Urgent, "owner-a", "owner-a", Now);
        await operationsStore.AddWorkOrderAsync(workOrder);
        var links = await operationsStore.GetAlarmLinksAsync(tenantA, new HashSet<Guid> { alarm.Id }, default);
        Assert.Equal(workOrder.Number, links[alarm.Id].WorkOrderNumber);
        Assert.Equal(incident.Status, links[alarm.Id].Status);
        await operationsStore.AddWorkOrderActivityAsync(WorkOrderActivity.Create(
            Guid.NewGuid(), workOrder, "created", "owner-a", "数据库契约", Now));
        Assert.Equal(workOrder.Id, Assert.Single(await operationsStore.ListWorkOrdersAsync(tenantA, WorkOrderStatus.Open, 10)).Id);
        Assert.Single(await operationsStore.ListWorkOrderActivitiesAsync(tenantA, workOrder.Id));
        Assert.Empty(await operationsStore.ListResponderGroupsAsync(tenantB));
        var immutableRuleError = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            $"UPDATE automation_rules SET name = 'Changed' WHERE id = '{rule.Id}';"));
        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState, immutableRuleError.SqlState);

        var issuedClient = ApiClient.Issue(Guid.NewGuid(), tenantA, "External BMS", [IntegrationScopes.TelemetryRead], Now);
        await apiClientStore.AddAsync(issuedClient.Client);
        Assert.True((await apiClientStore.FindAsync(issuedClient.Client.Id))?.Verify(issuedClient.Secret));
        var accessToken = new ApiAccessToken(Guid.NewGuid(), issuedClient.Client.Id, tenantA, new string('a', 64), new HashSet<string> { IntegrationScopes.TelemetryRead }, Now, Now.AddHours(1), null);
        await tokenStore.AddAsync(accessToken);
        Assert.Equal(accessToken.Id, (await tokenStore.FindByHashAsync(accessToken.TokenHash))?.Id);
        var webhook = WebhookSubscription.Create(Guid.NewGuid(), tenantA, "Operations", new Uri("https://hooks.example.test/iot"), ["telemetry.updated"], "protected-secret", Now);
        await webhookStore.AddAsync(webhook);
        Assert.Single(await webhookStore.ListForEventAsync(tenantA, "telemetry.updated"));
        var delivery = WebhookDelivery.Create(webhook.Id, tenantA, "event-001", "telemetry.updated", "trace-webhook", JsonSerializer.SerializeToElement(new { value = 1 }), Now);
        await deliveryStore.AddAsync(delivery);
        Assert.Equal(delivery.Id, Assert.Single(await deliveryStore.ListDueAsync(Now, 10)).Id);
        Assert.True(await deliveryStore.TryUpdateAsync(delivery.Succeed(Now), delivery.Revision));
        var dataSink = DataSinkSubscription.Create(
            Guid.NewGuid(), tenantA, "MQTT analytics", DataSinkKind.Mqtt,
            ["telemetry.updated"], "protected-configuration", Now);
        await dataSinkStore.AddAsync(dataSink);
        Assert.Equal(dataSink.Id, Assert.Single(await dataSinkStore.ListForEventAsync(tenantA, "telemetry.updated")).Id);
        var dataSinkDelivery = DataSinkDelivery.Create(
            dataSink.Id, tenantA, "event-001", "telemetry.updated", "trace-sink",
            JsonSerializer.SerializeToElement(new { value = 1 }), Now);
        await dataSinkDeliveryStore.AddAsync(dataSinkDelivery);
        Assert.Equal(dataSinkDelivery.Id, Assert.Single(await dataSinkDeliveryStore.ListDueAsync(Now, 10)).Id);
        Assert.True(await dataSinkDeliveryStore.TryUpdateAsync(dataSinkDelivery.Succeed(Now), dataSinkDelivery.Revision));

        var gatewayReport = new GatewayRuntimeReport(
            "gateway-contract-test",
            Now,
            Now.AddSeconds(5),
            [new GatewayDriverManifestReport(
                "core.modbus-tcp",
                "1.0.0",
                "Modbus TCP",
                "IoTPlatform",
                ["poll"],
                ["tcp"],
                Models: ["Generic Modbus TCP device"],
                PlatformContractRange: "1.x",
                TransportConfigSchema: "{\"type\":\"object\",\"required\":[\"host\"]}",
                DeviceConfigSchema: "{\"type\":\"object\"}",
                IsolationMode: "InProcess",
                ResourceLimits: new GatewayDriverResourceLimitsReport(10_000, 1, 30_000, 1),
                License: "Apache-2.0",
                Support: "Contract test",
                Certification: new GatewayDriverCertificationReport(
                    "protocol-fixture",
                    Now,
                    "tests/fixture.cs",
                    ["poll"],
                    ["hardware"]))],
            [new GatewayDriverInstanceReport(Guid.NewGuid(), parent.Id, "core.modbus-tcp", "1.0.0", "Running", 10, 1, 0, 0, 0, Now, null)],
            new GatewayHostMetrics("gateway-host", "Linux", "X64", "X64", 10, 4, 12.5, 256_000_000, 64_000_000, 1_000_000_000, 500_000_000, 30, 480, 3.2), Edge: new GatewayEdgeReport([new(tenantA, parent.Id, 12, 1, 2, 500, Now, "edge.profile_unavailable", 3)], Now, true, 268435456, 50000, 72, 1000, 100000))
        { MessagingEnabled = true };
        await gatewayRuntimeStore.UpsertAsync(gatewayReport);
        var activeGateway = Assert.Single(await gatewayRuntimeStore.ListActiveAsync(Now));
        Assert.Equal(gatewayReport.GatewayId, activeGateway.GatewayId);
        Assert.True(activeGateway.MessagingEnabled);
        Assert.Equal(12, Assert.Single(activeGateway.Edge!.Devices).Pending);
        Assert.Equal(3, Assert.Single(activeGateway.Edge.Devices).Rejected);
        var activeManifest = Assert.Single(activeGateway.Manifests);
        Assert.Equal("core.modbus-tcp", activeManifest.DriverId);
        Assert.Equal("Generic Modbus TCP device", Assert.Single(activeManifest.Models!));
        Assert.Contains("host", activeManifest.TransportConfigSchema, StringComparison.Ordinal);
        Assert.Equal(30_000, activeManifest.ResourceLimits?.OperationTimeoutMilliseconds);
        Assert.Equal("Apache-2.0", activeManifest.License);
        Assert.Equal("protocol-fixture", activeManifest.Certification?.Level);
        Assert.Equal("poll", Assert.Single(activeManifest.Certification!.VerifiedScenarios));
        Assert.Equal("hardware", Assert.Single(activeManifest.Certification.PendingScenarios));
        Assert.Equal(12.5, activeGateway.Host?.CpuLoadPercent);
        Assert.Empty(await gatewayRuntimeStore.ListActiveAsync(Now.AddMinutes(1)));

        var observationMessage = new DeviceMessageEnvelope(
            "1.0", "outbox-001", tenantA, parent.Id, null, productA.Id, 1,
            DeviceMessageKind.Telemetry, DeviceMessageSource.Gateway, Now, Now, 3,
            TelemetryQuality.Good, "trace-outbox",
            new Dictionary<string, JsonElement> { ["input.voltage"] = JsonSerializer.SerializeToElement(221.0) });
        var observation = new TelemetryObservation(
            Guid.NewGuid(), tenantA, observationMessage.MessageId, observationMessage,
            new IngestionReceipt(observationMessage.MessageId, false, true, false, Now),
            TelemetryObservationStatus.Pending, 0, Now, Now, null, null, 0);
        await observationStore.EnqueueAsync(observation);
        await observationStore.EnqueueAsync(observation);
        var claimedObservation = Assert.Single(await observationStore.ClaimDueAsync(Now, 10));
        Assert.Equal(observationMessage.DeviceId, claimedObservation.Message.DeviceId);
        Assert.True(await observationStore.TryUpdateAsync(
            claimedObservation with
            {
                Status = TelemetryObservationStatus.Processed,
                ProcessedAt = Now,
                Revision = claimedObservation.Revision + 1,
            },
            claimedObservation.Revision));

        await VerifyDurableOperationsAsync(scope.ServiceProvider, tenantA, tenantB, parent.Id);

        var auditEvent = AuditEvent.Create(
            Guid.NewGuid(),
            tenantA,
            "operator-1",
            PlatformActions.CommandsExecute,
            "device",
            parent.Id,
            AuditOutcome.Succeeded,
            "trace-test",
            "127.0.0.1",
            "test command",
            Now);
        await auditStore.AppendAsync(auditEvent);
        Assert.Equal(auditEvent.Id, Assert.Single(await auditStore.ListRecentAsync(tenantA, 10)).Id);
        var immutableAuditError = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            $"DELETE FROM audit_events WHERE id = '{auditEvent.Id}';"));
        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState, immutableAuditError.SqlState);

        await ExecuteAsync(
            connectionString,
            "UPDATE platform_schema_migrations SET checksum = repeat('0', 64) WHERE migration_id = '0001_initial';");
        var checksumError = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await migrator.CheckAsync());
        Assert.Contains("已发布迁移不可修改", checksumError.Message, StringComparison.Ordinal);
    }

    private static async Task VerifyPlatformConfigurationAsync(IServiceProvider services, Guid tenantId, Guid otherTenantId, Guid deviceId)
    {
        var locations = services.GetRequiredService<IDeviceLocationStore>();
        var location = DeviceLocation.Create(tenantId, deviceId, "Fixed", 113.2, 23.1, null, null, 300, 1, Now, "园区东门");
        Assert.True(await locations.TrySaveAsync(location, 0));
        Assert.False(await locations.TrySaveAsync(location, 0));
        Assert.Null(await locations.FindAsync(otherTenantId, deviceId));
        Assert.Equal(113.2, (await locations.FindAsync(tenantId, deviceId))?.Longitude);
        Assert.Equal("园区东门", (await locations.FindAsync(tenantId, deviceId))?.Label);
        Assert.Equal(deviceId, Assert.Single(await locations.ListAsync(tenantId, null, 1)).DeviceId);
        Assert.Empty(await locations.ListAsync(tenantId, deviceId, 1));
        var locationWrites = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ => await locations.TrySaveAsync(location with { Revision = 2 }, 1)));
        Assert.Single(locationWrites, value => value);
        Assert.False(await locations.TryDeleteAsync(tenantId, deviceId, 1));
        var settings = TenantMapSettings.Create(tenantId, TenantMapSettings.DefaultStyleUrl, 1, Now);
        Assert.True(await locations.TrySaveSettingsAsync(settings, 0));
        Assert.False(await locations.TrySaveSettingsAsync(settings, 0));
        Assert.Equal(settings.StyleUrl, (await locations.GetSettingsAsync(tenantId))?.StyleUrl);
        var visualizations = services.GetRequiredService<IVisualizationDashboardStore>();
        var widget = new DashboardWidget("metric", "device-metric", "设备数", 0, 0, 3, 2, JsonSerializer.SerializeToElement(new { }));
        var board = VisualizationDashboard.Create(Guid.NewGuid(), tenantId, "园区", "Field", null, [widget], Now);
        Assert.True(await visualizations.TrySaveAsync(board, 0));
        Assert.True(await visualizations.TrySaveAsync(board with { Id = Guid.NewGuid(), Name = "农田" }, 0));
        Assert.Equal(2, (await visualizations.ListAsync(tenantId)).Count);
        Assert.Empty(await visualizations.ListAsync(otherTenantId));
        var saved = await visualizations.FindAsync(tenantId, board.Id);
        Assert.Equal("device-metric", Assert.Single(saved!.Widgets).Type);
        var writes = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ => await visualizations.TrySaveAsync(board with { Revision = 2, Name = "园区监控" }, 1)));
        Assert.Single(writes, value => value);
        Assert.Equal("园区监控", (await visualizations.FindAsync(tenantId, board.Id))?.Name);
        Assert.False(await visualizations.TryDeleteAsync(tenantId, board.Id, 1));
        Assert.True(await visualizations.TryDeleteAsync(tenantId, board.Id, 2));
        Assert.True(await locations.TryDeleteAsync(tenantId, deviceId, 2));
    }

    private static async Task VerifyDurableOperationsAsync(IServiceProvider services, Guid tenantId, Guid otherTenantId, Guid deviceId)
    {
        var store = services.GetRequiredService<IPlatformDocumentStore>();
        var scene = new PlatformDocument(Guid.NewGuid(), tenantId, "automation-scene", "设备无数据", "Enabled", Now,
            DocumentData.Write(new { name = "设备无数据" }), 1, Now);
        Assert.True(await store.TrySaveAsync(scene, 0));
        Assert.False(await store.TrySaveAsync(scene, 0));
        Assert.Null(await store.FindAsync(otherTenantId, scene.Kind, scene.Id));
        var races = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.TrySaveAsync(scene with { Revision = 2 }, 1).AsTask()));
        Assert.Single(races, saved => saved);
        var execution = new PlatformDocument(Guid.NewGuid(), tenantId, "scene-execution", "设备无数据日报", "Pending", Now,
            DocumentData.Write(new { sceneId = scene.Id }), 1, Now, scene.Id);
        Assert.True(await store.TrySaveAsync(execution, 0));
        var due = await store.QueryAsync(null, "scene-execution", new(1, 10, "日报", "Pending", Now));
        Assert.Equal(1, due.Total); Assert.Equal(execution.Id, Assert.Single(due.Items).Id);
        Assert.Equal(scene.Id, (await store.FindAsync(tenantId, execution.Kind, execution.Id))?.ParentId);
        Assert.Equal(0, (await store.QueryAsync(tenantId, execution.Kind, new(ExcludedParentIds: new HashSet<Guid> { scene.Id }))).Total);
        Assert.Equal(0, (await store.QueryAsync(tenantId, execution.Kind, new(ExcludedIds: new HashSet<Guid> { execution.Id }))).Total);
        Assert.Equal(0, (await store.QueryAsync(otherTenantId, execution.Kind, new())).Total);
        Assert.False(await store.TryDeleteAsync(tenantId, execution.Kind, execution.Id, 2));
        Assert.True(await store.TryDeleteAsync(tenantId, execution.Kind, execution.Id, 1));
        var alarms = services.GetRequiredService<IAlarmStore>();
        var alarm = new Alarm(Guid.NewGuid(), tenantId, Guid.Empty, deviceId, "scene.no-data", AlarmSeverity.Warning,
            AlarmStatus.Active, "无数据", "scene-test", 1, Now, Now, null, null, null, null, scene.Id);
        await alarms.UpsertAsync(alarm);
        Assert.Equal(scene.Id, (await alarms.FindAsync(tenantId, alarm.Id))?.SceneId);
        Assert.Equal(Guid.Empty, (await alarms.FindOpenAsync(tenantId, scene.Id, deviceId))?.RuleId);
        var referenced = await Assert.ThrowsAsync<PostgresException>(() => store.TryDeleteAsync(tenantId, scene.Kind, scene.Id, 2).AsTask());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, referenced.SqlState);
    }

    private static async Task ResetDatabaseAsync(string connectionString)
    {
        var connectionStringBuilder = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("iot_platform_test", connectionStringBuilder.Database);
        await ExecuteAsync(
            connectionString,
            """
            DROP TABLE IF EXISTS device_locations CASCADE;
            DROP TABLE IF EXISTS tenant_map_settings CASCADE;
            DROP TABLE IF EXISTS visualization_dashboards CASCADE;
            DROP TABLE IF EXISTS telemetry_samples CASCADE;
            DROP TABLE IF EXISTS device_events CASCADE;
            DROP TABLE IF EXISTS gateway_runtime_reports CASCADE;
            DROP TABLE IF EXISTS telemetry_observation_outbox CASCADE;
            DROP TABLE IF EXISTS data_sink_deliveries CASCADE;
            DROP TABLE IF EXISTS data_sink_subscriptions CASCADE;
            DROP TABLE IF EXISTS webhook_deliveries CASCADE;
            DROP TABLE IF EXISTS webhook_subscriptions CASCADE;
            DROP TABLE IF EXISTS api_access_tokens CASCADE;
            DROP TABLE IF EXISTS api_clients CASCADE;
            DROP TABLE IF EXISTS operations_work_order_activities CASCADE;
            DROP TABLE IF EXISTS operations_notifications CASCADE;
            DROP TABLE IF EXISTS operations_alarm_incidents CASCADE;
            DROP TABLE IF EXISTS operations_work_orders CASCADE;
            DROP TABLE IF EXISTS operations_escalation_policies CASCADE;
            DROP TABLE IF EXISTS operations_responder_groups CASCADE;
            DROP TABLE IF EXISTS alarms CASCADE;
            DROP TABLE IF EXISTS rule_evaluation_states CASCADE;
            DROP TABLE IF EXISTS automation_rules CASCADE;
            DROP TABLE IF EXISTS batch_command_tasks CASCADE;
            DROP TABLE IF EXISTS command_observation_outbox CASCADE;
            DROP TABLE IF EXISTS device_commands CASCADE;
            DROP TABLE IF EXISTS device_shadows CASCADE;
            DROP TABLE IF EXISTS device_latest_values CASCADE;
            DROP TABLE IF EXISTS ingested_device_messages CASCADE;
            DROP TABLE IF EXISTS audit_events CASCADE;
            DROP TABLE IF EXISTS device_diagnostic_traces CASCADE;
            DROP TABLE IF EXISTS device_diagnostic_sessions CASCADE;
            DROP TABLE IF EXISTS asset_import_plans CASCADE;
            DROP TABLE IF EXISTS asset_placements CASCADE;
            DROP TABLE IF EXISTS asset_nodes CASCADE;
            DROP TABLE IF EXISTS asset_catalogues CASCADE;
            DROP TABLE IF EXISTS solution_packages CASCADE;
            DROP TABLE IF EXISTS solution_installations CASCADE;
            DROP TABLE IF EXISTS tenant_dashboards CASCADE;
            DROP TABLE IF EXISTS identity_directory_entries CASCADE;
            DROP TABLE IF EXISTS resource_grants CASCADE;
            DROP TABLE IF EXISTS tenant_memberships CASCADE;
            DROP TABLE IF EXISTS device_connection_states CASCADE;
            DROP TABLE IF EXISTS device_credentials CASCADE;
            DROP TABLE IF EXISTS devices CASCADE;
            DROP TABLE IF EXISTS product_profiles CASCADE;
            DROP TABLE IF EXISTS platform_documents CASCADE;
            DROP TABLE IF EXISTS tenants CASCADE;
            DROP TABLE IF EXISTS platform_schema_migrations CASCADE;
            DROP FUNCTION IF EXISTS prevent_audit_event_mutation() CASCADE;
            DROP FUNCTION IF EXISTS protect_published_profile_version() CASCADE;
            DROP FUNCTION IF EXISTS ensure_device_profile_published() CASCADE;
            DROP FUNCTION IF EXISTS protect_published_automation_rule() CASCADE;
            """);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static ProductProfile CreatePublishedProfile(Guid id, Guid tenantId, string model) =>
        ProductProfile.CreateDraft(
            id,
            id,
            tenantId,
            "UPS",
            "Vendor",
            model,
            1,
            "simulator",
            "1.x",
            "{}",
            "{}",
            [
                PointDefinition.Create(
                    "input.voltage",
                    "Input voltage",
                    CapabilityDataType.Decimal,
                    PointAccessMode.Read,
                    unit: "V",
                    samplingMode: SamplingMode.Push),
            ],
            [],
            [],
            null,
            "1.x",
            Now).Publish(Now);
}
