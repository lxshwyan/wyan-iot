using System.Reflection;
using System.Runtime.ExceptionServices;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class EdgeRecoveryTests
{
    [Fact]
    public async Task Collection_continues_without_the_control_store_and_restarts_from_disk_before_backfilling_the_original_messages()
    {
        var directory = Path.Combine(Path.GetTempPath(), "iot-edge-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var now = DateTimeOffset.UtcNow; var clock = new EdgeClock(now);
            var tenant = Guid.NewGuid(); var profileId = Guid.NewGuid(); var deviceId = Guid.NewGuid();
            var tenants = new InMemoryTenantAccessStore();
            await tenants.CreateTenantWithOwnerAsync(Tenant.Create(tenant, "Offline test", now), TenantMembership.Create(tenant, "owner", TenantRole.Owner, now));
            var products = new InMemoryProductProfileStore();
            var profile = ProductProfile.CreateDraft(profileId, profileId, tenant, "Sensor", "Test", "T1", 1, "core.simulator", "1.x", "{}", "{}",
                [PointDefinition.Create("temperature", "Temperature", CapabilityDataType.Decimal, PointAccessMode.Read,
                    samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 100)], [], [], null, "1.x", now).Publish(now);
            await products.AddAsync(profile);
            var devices = new InMemoryDeviceStore();
            await devices.AddAsync(Device.Register(deviceId, tenant, profileId, null, "Sensor", "offline-test", DeviceKind.Device, "{}", "{}", now,
                DeviceConnectionMode.DriverManaged).Activate(now, false));
            var online = true; var latest = new InMemoryLatestDeviceStateStore(); var series = new InMemoryTelemetryTimeSeriesStore();
            var services = new ServiceCollection();
            services.AddSingleton<ITenantAccessStore>(Remote<ITenantAccessStore>.Wrap(tenants, () => online));
            services.AddSingleton<IDeviceStore>(Remote<IDeviceStore>.Wrap(devices, () => online));
            services.AddSingleton<IProductProfileStore>(products);
            services.AddSingleton<IDeviceConnectionStateStore, InMemoryDeviceConnectionStateStore>();
            services.AddSingleton<IPlatformDocumentStore, InMemoryPlatformDocumentStore>();
            services.AddSingleton<IMessageDeduplicationStore>(new InMemoryMessageDeduplicationStore(TimeProvider.System));
            services.AddSingleton<ILatestDeviceStateStore>(latest); services.AddSingleton<ITelemetryTimeSeriesStore>(series);
            services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>(); services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
            services.AddSingleton<IPlatformRealtimePublisher, NullPlatformRealtimePublisher>(); services.AddSingleton<ITelemetryMessageObserver, NullTelemetryMessageObserver>();
            services.AddSingleton<TimeProvider>(TimeProvider.System); services.AddSingleton(new DataPipelineOptions()); services.AddSingleton<DataPipelineSampling>();
            services.AddScoped<DataPipelineDiagnostics>(); services.AddScoped<TelemetryIngestionService>();
            await using var provider = services.BuildServiceProvider(true);
            var scopes = provider.GetRequiredService<IServiceScopeFactory>();
            var options = new EdgeStorageOptions(Path.Combine(directory, "state"));
            var keys = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(directory, "keys")));
            int before;
            using (var store = new EdgeDataStore(options, clock, keys))
            {
                var configuration = new EdgeConfigurationProvider(scopes, TimeProvider.System, NullLogger<EdgeConfigurationProvider>.Instance, store);
                Assert.NotNull(await configuration.ReadAsync(default)); online = false;
                await CollectAsync(provider, configuration, store, 2);
                before = store.Status().Devices.Sum(d => d.Pending); Assert.True(before >= 2);
                Assert.Equal(0, await new EdgeDeliveryWorker(store, scopes, clock, NullLogger<EdgeDeliveryWorker>.Instance).DeliverAsync());
                Assert.Equal(before, store.Status().Devices.Sum(d => d.Pending));
            }
            using (var reopened = new EdgeDataStore(options, clock, keys))
            {
                var configuration = new EdgeConfigurationProvider(scopes, TimeProvider.System, NullLogger<EdgeConfigurationProvider>.Instance, reopened);
                Assert.NotNull(await configuration.ReadAsync(default)); Assert.True(configuration.Offline);
                await CollectAsync(provider, configuration, reopened, before + 2);
                var original = reopened.Pending(500).Select(p => p.Message).ToArray();
                // Include the failed first delivery after its retry delay, preserving identity and event time.
                clock.Advance(TimeSpan.FromMinutes(1)); original = reopened.Pending(500).Select(p => p.Message).ToArray();
                Assert.True(original.Length >= before + 2); online = true;
                var delivered = await new EdgeDeliveryWorker(reopened, scopes, clock, NullLogger<EdgeDeliveryWorker>.Instance).DeliverAsync();
                Assert.Equal(original.Length, delivered); Assert.Empty(reopened.Pending());
                Assert.Empty(await latest.GetAsync(tenant, deviceId));
                var history = await series.QueryAsync(new(tenant, deviceId, "temperature", now.AddMinutes(-1), clock.GetUtcNow().AddMinutes(1), 500));
                Assert.Equal(original.Length, history.Items.Count);
                Assert.All(original, message => Assert.Contains(history.Items, point => point.MessageId == message.MessageId && point.ObservedAt == message.ObservedAt));
                var traces = await provider.GetRequiredService<IPlatformDocumentStore>().QueryAsync(tenant, DataPipelineDiagnostics.Kind, new(ParentId: deviceId));
                Assert.Contains(traces.Items, row => row.State == "StoredLate" && row.Read<DataPipelineRecord>().Steps.Any(s => s.Stage == "Recovery"));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task CollectAsync(ServiceProvider provider, EdgeConfigurationProvider configuration, EdgeDataStore store, int count)
    {
        await using var runtime = new DriverRuntimeManager(); runtime.Register(new SimulatorDriverFactory());
        await using var coordinator = new DeviceDriverCoordinator(runtime, provider.GetRequiredService<IServiceScopeFactory>(),
            new BoundedIngestionPipeline(100, 10), TimeProvider.System, NullLogger<DeviceDriverCoordinator>.Instance, configuration, store);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var task = coordinator.RunAsync(stop.Token);
        try
        {
            for (var i = 0; i < 40 && store.Status().Devices.Sum(d => d.Pending) < count; i++) await Task.Delay(100, stop.Token);
            Assert.True(store.Status().Devices.Sum(d => d.Pending) >= count);
        }
        finally { await stop.CancelAsync(); try { await task; } catch (OperationCanceledException) { } }
    }

    private sealed class EdgeClock(DateTimeOffset now) : TimeProvider
    { public override DateTimeOffset GetUtcNow() => now; public void Advance(TimeSpan delta) => now += delta; }

    public class Remote<T> : DispatchProxy where T : class
    {
        private T _target = null!; private Func<bool> _online = null!;
        public static T Wrap(T target, Func<bool> online)
        { var proxy = Create<T, Remote<T>>(); var state = (Remote<T>)(object)proxy; state._target = target; state._online = online; return proxy; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (!_online()) throw new IOException("Control store is unavailable.");
            try { return method!.Invoke(_target, args); }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); throw; }
        }
    }
}
