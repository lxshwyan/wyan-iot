using System.Text.Json;
using IoTPlatform.Adapters.NewLifeIoT;
using IoTPlatform.BuildingBlocks.Drivers;
using NewLife.IoT;
using NewLife.IoT.Drivers;
using NewLife.IoT.Models;
using NewLife.IoT.ThingModels;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class NewLifeIoTDriverAdapterTests
{
    [Fact]
    public async Task Adapter_retries_one_incomplete_successful_read()
    {
        var native = new FixtureDriver { EmptyReadsRemaining = 1 };
        await using var adapter = new NewLifeIoTDriverAdapter(Manifest(), native);
        var context = Context();
        await adapter.StartAsync(context, new RecordingSink(), CancellationToken.None);

        var result = await adapter.ReadAsync(new DriverReadRequest(context.Points), CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(2, native.ReadCalls);
        Assert.Equal(2, result.Values.Count);
    }

    [Fact]
    public async Task Adapter_rejects_incomplete_success_after_retry()
    {
        var native = new FixtureDriver { EmptyReadsRemaining = 2 };
        await using var adapter = new NewLifeIoTDriverAdapter(Manifest(), native);
        var context = Context();
        await adapter.StartAsync(context, new RecordingSink(), CancellationToken.None);

        var result = await adapter.ReadAsync(new DriverReadRequest(context.Points), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("newlife.read_incomplete", result.ErrorCode);
        Assert.Equal(2, native.ReadCalls);
        Assert.Empty(result.Values);
    }

    [Fact]
    public async Task Adapter_bridges_poll_write_command_push_event_connection_discovery_and_diagnostics()
    {
        var native = new FixtureDriver();
        var adapter = new NewLifeIoTDriverAdapter(
            Manifest(),
            native,
            _ => "{\"Host\":\"fixture.local\"}");
        var sink = new RecordingSink();
        var context = Context();

        await adapter.StartAsync(context, sink, CancellationToken.None);

        Assert.Equal("fixture.local", native.Parameter?.Host);
        Assert.Equal("float", native.Device!.Specification!.GetProperty("temperature")!.DataType!.Type);
        Assert.Equal(ByteOrder.CDAB, native.Device.Specification.GetProperty("temperature")!.DataType!.Specs!.Order);
        Assert.Equal([DriverConnectionStatus.Connecting, DriverConnectionStatus.Online], sink.Connections.Select(item => item.Status));

        var read = await adapter.ReadAsync(new DriverReadRequest(context.Points), CancellationToken.None);
        Assert.True(read.Succeeded);
        Assert.Equal(21.5, read.Values[0].Value.GetDouble());
        Assert.Equal(-55, read.Metadata!["signalStrength"].GetInt32());

        var write = await adapter.WriteAsync(
            new DriverWriteRequest([new DriverWriteItem(context.Points[1], JsonSerializer.SerializeToElement(true))]),
            CancellationToken.None);
        Assert.True(write.Succeeded);
        Assert.True(native.LastWrites.Single().Value is true);

        var mapped = await adapter.InvokeAsync(
            new DriverCommandRequest("relay.open", Json("{\"state\":true}"), "mapped-1", DateTimeOffset.UtcNow.AddMinutes(1)),
            CancellationToken.None);
        Assert.True(mapped.Succeeded);
        Assert.Equal("relay", mapped.Output["pointId"].GetString());

        var control = await adapter.InvokeAsync(
            new DriverCommandRequest("calibrate", Json("{\"offset\":2}"), "control-1", DateTimeOffset.UtcNow.AddMinutes(1)),
            CancellationToken.None);
        Assert.True(control.Succeeded);
        Assert.Equal(2, control.Output["acceptedOffset"].GetInt64());

        native.Push(22.25);
        Assert.Contains(sink.Messages, item => item.Values.Any(value => value.PointId == "temperature" && value.Value.GetDouble() == 22.25));

        Assert.Equal(1, await native.Device.PostPropertyAsync(context.ExternalId, new Dictionary<string, object?> { ["temperature"] = 23.5 }));
        Assert.Equal(1, await native.Device.PostDataAsync(context.ExternalId, [new DataModel { Name = "temperature", Value = "24.5" }]));
        Assert.Equal(1, await native.Device.PostEventAsync(context.ExternalId, [new EventModel { Type = "alert", Name = "overheat", Remark = "hot" }]));
        Assert.Contains(sink.Messages, item => item.EventType == "overheat");

        await native.Device.SetOnlineAsync([new DeviceInfo { Code = "child-01", Name = "Rack sensor", ProductCode = "sensor" }]);
        Assert.Contains(sink.Discovered, item => item.ExternalId == "child-01" && item.Metadata["newlife.status"] == "online");
        Assert.Equal(0, await native.Device.PostDataAsync("child-02", [new DataModel { Name = "temperature", Value = "25" }]));
        Assert.Contains(sink.Discovered, item => item.ExternalId == "child-02" && item.Metadata["newlife.status"] == "data-received-unbound");

        var discovered = new List<DiscoveredDevice>();
        await foreach (var item in adapter.DiscoverAsync(CancellationToken.None))
            discovered.Add(item);
        Assert.Contains(discovered, item => item.ExternalId == "scan-01");

        adapter.SetDiagnostics(true);
        Assert.True(native.Diagnostics);
        adapter.SetDiagnostics(false);
        Assert.False(native.Diagnostics);

        await adapter.StopAsync(CancellationToken.None);
        Assert.Equal(DriverConnectionStatus.Offline, sink.Connections.Last().Status);
    }

    private static DriverManifest Manifest() => new(
        "test.newlife", "1.0.0", "1.x", "fixture", "Fixture", ["fixture"],
        new HashSet<string> { DriverCapabilities.Poll, DriverCapabilities.Push, DriverCapabilities.Write, DriverCapabilities.Command, DriverCapabilities.Discover },
        new HashSet<string> { "tcp" }, "{}", "{}", DriverIsolationMode.InProcess,
        DriverResourceLimits.Default, typeof(FixtureDriver).FullName!, null, null, "MIT", "fixture");

    private static DriverStartContext Context() => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        "gateway-01",
        Guid.NewGuid(),
        Json("{\"host\":\"ignored\"}"),
        Json("{\"byteOrder\":\"BigEndian\",\"wordOrder\":\"LittleEndian\",\"functionMappings\":{\"relay.open\":{\"pointId\":\"relay\",\"valueParameter\":\"state\"}}}"),
        [
            new DriverPoint("temperature", "4x0001", "Decimal", 4),
            new DriverPoint("relay", "0x0001", "Boolean", 1)
        ]);

    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();

    private sealed class FixtureParameter : IDriverParameter
    {
        public string? Host { get; set; }
    }

    private sealed class FixtureDriver : DriverBase<Node, FixtureParameter>, IDiscoverableDriver
    {
        public FixtureParameter? Parameter { get; private set; }
        public IDevice? Device { get; private set; }
        public Node? CurrentNode { get; private set; }
        public WriteRequest[] LastWrites { get; private set; } = [];
        public int EmptyReadsRemaining { get; set; }
        public int ReadCalls { get; private set; }

        public override Task<INode> OpenAsync(IDevice device, IDriverParameter? parameter, CancellationToken cancellationToken = default)
        {
            Device = device;
            Parameter = Assert.IsType<FixtureParameter>(parameter);
            CurrentNode = new Node { Driver = this, Device = device, Parameter = parameter };
            return Task.FromResult<INode>(CurrentNode);
        }

        public override Task<ReadResult> ReadAsync(INode node, IPoint[] points, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (EmptyReadsRemaining > 0)
            {
                EmptyReadsRemaining--;
                return Task.FromResult(ReadResult.Success([], []));
            }
            var result = ReadResult.Success(points, [21.5, false]);
            result["signalStrength"] = -55;
            return Task.FromResult(result);
        }

        public override Task<WriteResult> WriteAsync(INode node, WriteRequest[] requests, CancellationToken cancellationToken = default)
        {
            LastWrites = requests;
            return Task.FromResult(WriteResult.SuccessBatch(requests.Length));
        }

        public override Task<ControlResult> ControlAsync(INode node, ControlRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(ControlResult.Success(new Dictionary<string, object?>
            {
                ["acceptedOffset"] = request.Parameters["offset"]
            }));

        public Task<IEnumerable<IDeviceInfo>> DiscoverAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            => Task.FromResult<IEnumerable<IDeviceInfo>>([new DeviceInfo { Code = "scan-01", Name = "Discovered sensor", ProductCode = "sensor" }]);

        public void Push(double value)
        {
            var point = Device!.Points!.Single(item => item.Name == "temperature");
            RaiseDataReceived(CurrentNode!, [point], ReadResult.Success([point], [value]));
        }
    }

    private sealed class RecordingSink : IDriverDataSink
    {
        public List<DriverPushMessage> Messages { get; } = [];
        public List<DriverConnectionChange> Connections { get; } = [];
        public List<DiscoveredDevice> Discovered { get; } = [];

        public ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken)
        {
            Connections.Add(change);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken)
        {
            Discovered.Add(device);
            return ValueTask.CompletedTask;
        }
    }
}
