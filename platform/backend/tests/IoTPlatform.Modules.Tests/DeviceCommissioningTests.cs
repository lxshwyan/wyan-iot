using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class DeviceCommissioningTests
{
    [Fact]
    public async Task Run_is_bounded_exclusive_cancellable_and_redacts_stage_evidence()
    {
        var now = new DateTimeOffset(2026, 10, 18, 1, 0, 0, TimeSpan.Zero);
        var time = new MutableTimeProvider(now);
        var store = new InMemoryDeviceCommissioningStore();
        var service = new DeviceCommissioningService(store, new SystemIdGenerator(), time);
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var run = await service.StartAsync(
            tenantId, deviceId, "operator", "gateway-a", ["input.voltage"], null, 60);

        await Assert.ThrowsAsync<DomainRuleException>(async () => await service.StartAsync(
            tenantId, deviceId, "operator", "gateway-a", ["input.voltage"], null, 60));
        var claimed = await store.TryClaimNextAsync("gateway-a", now);
        Assert.NotNull(claimed);
        claimed = claimed!.StartStage(DeviceCommissioningStageKind.ConfigurationPrecheck, now);
        claimed = await store.SaveAsync(claimed, "gateway-a");
        claimed = claimed.PassStage(
            DeviceCommissioningStageKind.ConfigurationPrecheck,
            now.AddMilliseconds(12),
            "配置通过",
            new { password = "must-not-leak", pointCount = 1 });
        claimed = await store.SaveAsync(claimed, "gateway-a");
        Assert.Contains("[REDACTED]", claimed.Stages[0].Evidence, StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-leak", claimed.Stages[0].Evidence, StringComparison.Ordinal);

        var cancellation = await service.CancelAsync(tenantId, run.Id);
        Assert.True(cancellation.CancellationRequested);
        claimed = await store.FindAsync(tenantId, run.Id, now) ?? throw new InvalidOperationException();
        Assert.True(claimed.CancellationRequested);
        var cancelled = await store.SaveAsync(claimed.Cancel(now.AddSeconds(1)), "gateway-a");
        Assert.Equal(DeviceCommissioningStatus.Cancelled, cancelled.Status);
        Assert.All(cancelled.Stages.Where(item => item.Status == DeviceCommissioningStageStatus.Cancelled),
            item => Assert.NotNull(item.EndedAt));
    }

    [Fact]
    public async Task Gateway_worker_runs_real_temporary_driver_connection_and_point_read()
    {
        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var tenants = new InMemoryTenantAccessStore();
        await tenants.CreateTenantWithOwnerAsync(
            Tenant.Create(tenantId, "Commissioning test", now),
            TenantMembership.Create(tenantId, "owner", TenantRole.Owner, now));
        var point = PointDefinition.Create(
            "temperature", "Temperature", CapabilityDataType.Decimal, PointAccessMode.Read,
            samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "holding:1");
        var profile = ProductProfile.CreateDraft(
            profileId, profileId, tenantId, "Controller", "Simulator", "SIM-1", 1,
            "core.simulator", "1.x", "{}", "{}", [point], [], [], null, "1.x", now).Publish(now);
        var products = new InMemoryProductProfileStore();
        await products.AddAsync(profile);
        var devices = new InMemoryDeviceStore();
        await devices.AddAsync(Device.Register(
            deviceId, tenantId, profileId, null, "Controller 1", "sim-commissioning-1",
            DeviceKind.Device, "{}", "{}", now, DeviceConnectionMode.DriverManaged));
        var runs = new InMemoryDeviceCommissioningStore();
        var commissioning = new DeviceCommissioningService(runs, new SystemIdGenerator(), TimeProvider.System);
        var run = await commissioning.StartAsync(
            tenantId, deviceId, "operator", "commissioning-test-gateway", ["temperature"], null, 30);

        var services = new ServiceCollection();
        services.AddSingleton<ITenantAccessStore>(tenants);
        services.AddSingleton<IProductProfileStore>(products);
        services.AddSingleton<IDeviceStore>(devices);
        services.AddSingleton<IDeviceConnectionStateStore, InMemoryDeviceConnectionStateStore>();
        services.AddSingleton<IMessageDeduplicationStore>(new InMemoryMessageDeduplicationStore(TimeProvider.System));
        services.AddSingleton<ILatestDeviceStateStore, InMemoryLatestDeviceStateStore>();
        services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>();
        services.AddSingleton<ITelemetryTimeSeriesStore, InMemoryTelemetryTimeSeriesStore>();
        services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
        services.AddSingleton<IDeviceDiagnosticStore, InMemoryDeviceDiagnosticStore>();
        services.AddSingleton<IDeviceCommissioningStore>(runs);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlatformRealtimePublisher, NullPlatformRealtimePublisher>();
        services.AddSingleton<ITelemetryMessageObserver, NullTelemetryMessageObserver>();
        services.AddSingleton<IIdGenerator, SystemIdGenerator>();
        services.AddScoped<DeviceDiagnosticCaptureService>();
        services.AddScoped<TelemetryIngestionService>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new SimulatorDriverFactory(new SimulatorOptions(SimulatorMode.Poll, TimeSpan.FromSeconds(1))));
        var pipeline = new BoundedIngestionPipeline(100, 10);
        await using var coordinator = new DeviceDriverCoordinator(
            runtime, provider.GetRequiredService<IServiceScopeFactory>(), pipeline, TimeProvider.System,
            NullLogger<DeviceDriverCoordinator>.Instance);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:Id"] = "commissioning-test-gateway",
        }).Build();
        var worker = new DeviceCommissioningWorker(
            runtime, coordinator, provider.GetRequiredService<IServiceScopeFactory>(), configuration,
            TimeProvider.System, NullLogger<DeviceCommissioningWorker>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(cancellation.Token);

        DeviceCommissioningRun? completed = null;
        for (var attempt = 0; attempt < 50 && completed?.IsTerminal != true; attempt++)
        {
            await Task.Delay(100, cancellation.Token);
            completed = await runs.FindAsync(tenantId, run.Id, DateTimeOffset.UtcNow, cancellation.Token);
        }
        await worker.StopAsync(CancellationToken.None);

        Assert.NotNull(completed);
        Assert.Equal(DeviceCommissioningStatus.Succeeded, completed!.Status);
        Assert.Equal(DeviceCommissioningStageStatus.Passed,
            completed.Stages.Single(item => item.Kind == DeviceCommissioningStageKind.Connection).Status);
        var read = completed.Stages.Single(item => item.Kind == DeviceCommissioningStageKind.PointRead);
        Assert.Equal(DeviceCommissioningStageStatus.Passed, read.Status);
        Assert.Contains("temperature", read.Evidence, StringComparison.Ordinal);
        Assert.Empty(runtime.ListSnapshots());
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
