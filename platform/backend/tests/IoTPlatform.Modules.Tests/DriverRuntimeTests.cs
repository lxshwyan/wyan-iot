using System.Text.Json;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.DriverRuntime;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class DriverRuntimeTests
{
    [Fact]
    public async Task Simulator_covers_poll_push_write_control_discovery_and_reload()
    {
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new SimulatorDriverFactory(new SimulatorOptions(SimulatorMode.Hybrid, TimeSpan.FromMilliseconds(20), ChildDeviceCount: 3)));
        var context = CreateContext();

        var started = await runtime.StartAsync("core.simulator", "1.0.0", context);
        Assert.Equal(DriverRuntimeState.Running, started.State);

        var read = await runtime.ReadAsync(context.InstanceId, new DriverReadRequest(context.Points));
        Assert.True(read.Succeeded);
        Assert.Equal(2, read.Values.Count);

        var write = await runtime.WriteAsync(context.InstanceId, new DriverWriteRequest([
            new DriverWriteItem(context.Points[0], JsonSerializer.SerializeToElement(28.5))
        ]));
        Assert.True(write.Succeeded);

        var command = await runtime.InvokeAsync(context.InstanceId, new DriverCommandRequest(
            "door.open", EmptyObject(), "test-door-open", DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.True(command.Succeeded);
        Assert.Equal("open", command.Output["reportedState"].GetString());

        using var pushTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await foreach (var message in runtime.ReadPushMessagesAsync(context.InstanceId, pushTimeout.Token))
        {
            Assert.NotEmpty(message.Values);
            break;
        }

        var discovered = await runtime.DiscoverAsync(context.InstanceId);
        Assert.Equal(3, discovered.Count);

        var reloaded = await runtime.ReloadAsync(context.InstanceId);
        Assert.Equal(DriverRuntimeState.Running, reloaded.State);
        Assert.Equal(context.InstanceId, reloaded.InstanceId);
    }

    [Fact]
    public async Task Runtime_enforces_timeout_and_rejects_unavailable_isolation()
    {
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new TestFactory(DriverIsolationMode.InProcess));
        var context = CreateContext();
        await runtime.StartAsync("test.slow", "1.0.0", context);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await runtime.ReadAsync(context.InstanceId, new DriverReadRequest(context.Points)));
        Assert.Equal(1, runtime.GetSnapshot(context.InstanceId).Timeouts);

        await using var isolatedRuntime = new DriverRuntimeManager();
        isolatedRuntime.Register(new TestFactory(DriverIsolationMode.Process));
        var error = await Assert.ThrowsAsync<DriverContractException>(async () =>
            await isolatedRuntime.StartAsync("test.slow", "1.0.0", context with { InstanceId = Guid.NewGuid() }));
        Assert.Equal("driver.runtime.isolation_unavailable", error.Code);
    }

    [Fact]
    public async Task Failed_start_is_retained_for_operations_visibility_and_can_retry()
    {
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new StartFailureFactory());
        var context = CreateContext();

        await Assert.ThrowsAsync<IOException>(async () =>
            await runtime.StartAsync("test.start-failure", "1.0.0", context));

        var snapshot = runtime.GetSnapshot(context.InstanceId);
        Assert.Equal(DriverRuntimeState.Faulted, snapshot.State);
        Assert.Equal("fixture connection failed", snapshot.LastError);
        Assert.Contains(runtime.ListSnapshots(), value => value.InstanceId == context.InstanceId);

        await Assert.ThrowsAsync<IOException>(async () =>
            await runtime.StartAsync("test.start-failure", "1.0.0", context));
        Assert.Equal(DriverRuntimeState.Faulted, runtime.GetSnapshot(context.InstanceId).State);
    }

    [Fact]
    public async Task Runtime_retains_connection_and_discovery_callbacks_and_toggles_optional_diagnostics()
    {
        await using var runtime = new DriverRuntimeManager();
        var factory = new EventDriverFactory();
        runtime.Register(factory);
        var context = CreateContext();

        await runtime.StartAsync(factory.Manifest.DriverId, factory.Manifest.Version, context);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await using var connectionReader = runtime.ReadConnectionChangesAsync(context.InstanceId, timeout.Token).GetAsyncEnumerator(timeout.Token);
        Assert.True(await connectionReader.MoveNextAsync());
        Assert.Equal(DriverConnectionStatus.Online, connectionReader.Current.Status);
        await using var discoveryReader = runtime.ReadDiscoveredDevicesAsync(context.InstanceId, timeout.Token).GetAsyncEnumerator(timeout.Token);
        Assert.True(await discoveryReader.MoveNextAsync());
        Assert.Equal("child-runtime-01", discoveryReader.Current.ExternalId);

        Assert.True(runtime.SetDiagnostics(context.InstanceId, true));
        Assert.True(factory.Created!.DiagnosticsEnabled);
        Assert.True(runtime.SetDiagnostics(context.InstanceId, false));
        Assert.False(factory.Created.DiagnosticsEnabled);
    }

    [Fact]
    public void Gateway_manifest_report_can_read_legacy_heartbeat_json()
    {
        const string legacyJson = """
            {
              "driverId":"core.legacy",
              "version":"1.0.0",
              "protocol":"Legacy TCP",
              "vendor":"Fixture",
              "capabilities":["poll"],
              "transportTypes":["tcp"]
            }
            """;

        var manifest = JsonSerializer.Deserialize<GatewayDriverManifestReport>(
            legacyJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(manifest);
        Assert.Equal("core.legacy", manifest.DriverId);
        Assert.Equal("{}", manifest.TransportConfigSchema);
        Assert.Equal("{}", manifest.DeviceConfigSchema);
        Assert.Equal("Unknown", manifest.IsolationMode);
        Assert.Null(manifest.ResourceLimits);
    }

    private static DriverStartContext CreateContext() => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        "sim-gateway-001",
        Guid.NewGuid(),
        EmptyObject(),
        EmptyObject(),
        [new DriverPoint("temperature", "T1", "number"), new DriverPoint("door.state", "D1", "string")]);

    private static JsonElement EmptyObject() => JsonDocument.Parse("{}").RootElement.Clone();

    private sealed class TestFactory(DriverIsolationMode isolationMode) : IPlatformDriverFactory
    {
        public DriverManifest Manifest { get; } = new(
            "test.slow", "1.0.0", "1.x", "test", "test", ["test"],
            new HashSet<string> { DriverCapabilities.Poll }, new HashSet<string> { "virtual" }, "{}", "{}",
            isolationMode, new DriverResourceLimits(1, 1, 100, 1), typeof(SlowDriver).FullName!, null, null, "MIT", "test");

        public IPlatformDeviceDriver Create() => new SlowDriver(Manifest);
    }

    private sealed class StartFailureFactory : IPlatformDriverFactory
    {
        public DriverManifest Manifest { get; } = new(
            "test.start-failure", "1.0.0", "1.x", "test", "test", ["test"],
            new HashSet<string> { DriverCapabilities.Poll }, new HashSet<string> { "tcp" }, "{}", "{}",
            DriverIsolationMode.InProcess, new DriverResourceLimits(1, 1, 1_000, 1), typeof(StartFailureDriver).FullName!, null, null, "MIT", "test");

        public IPlatformDeviceDriver Create() => new StartFailureDriver(Manifest);
    }

    private sealed class EventDriverFactory : IPlatformDriverFactory
    {
        public DriverManifest Manifest { get; } = new(
            "test.events", "1.0.0", "1.x", "test", "test", ["test"],
            new HashSet<string> { DriverCapabilities.Push, DriverCapabilities.Discover }, new HashSet<string> { "virtual" }, "{}", "{}",
            DriverIsolationMode.InProcess, DriverResourceLimits.Default, typeof(EventDriver).FullName!, null, null, "MIT", "test");
        public EventDriver? Created { get; private set; }
        public IPlatformDeviceDriver Create() => Created = new EventDriver(Manifest);
    }

    private sealed class EventDriver(DriverManifest manifest) : IPlatformDeviceDriver, IPlatformDriverDiagnostics
    {
        public DriverManifest Manifest { get; } = manifest;
        public bool DiagnosticsEnabled { get; private set; }
        public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
        {
            await sink.OnConnectionChangedAsync(new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow), cancellationToken);
            await sink.OnDiscoveredAsync(new DiscoveredDevice("child-runtime-01", "Child", "Device", EmptyObject(), EmptyObject(), new Dictionary<string, string>()), cancellationToken);
        }
        public void SetDiagnostics(bool enabled) => DiagnosticsEnabled = enabled;
        public ValueTask StopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken) { await Task.CompletedTask; yield break; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StartFailureDriver(DriverManifest manifest) : IPlatformDeviceDriver
    {
        public DriverManifest Manifest { get; } = manifest;
        public ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken) =>
            ValueTask.FromException(new IOException("fixture connection failed"));
        public ValueTask StopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken) { await Task.CompletedTask; yield break; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SlowDriver(DriverManifest manifest) : IPlatformDeviceDriver
    {
        public DriverManifest Manifest { get; } = manifest;
        public ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask StopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public async ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new DriverReadResult(true, []);
        }
        public ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken) { await Task.CompletedTask; yield break; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
