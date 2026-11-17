using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.Simulator;

public enum SimulatorMode
{
    Poll,
    Push,
    Hybrid
}

public sealed record SimulatorOptions(
    SimulatorMode Mode,
    TimeSpan PushInterval,
    int ChildDeviceCount = 0,
    int Seed = 42,
    int FailEveryOperations = 0,
    TimeSpan? ArtificialLatency = null)
{
    public static SimulatorOptions Default { get; } = new(SimulatorMode.Hybrid, TimeSpan.FromSeconds(1));
}

public sealed class SimulatorDriverFactory(SimulatorOptions? options = null) : IPlatformDriverFactory
{
    private readonly SimulatorOptions _options = options ?? SimulatorOptions.Default;

    public DriverManifest Manifest { get; } = new(
        "core.simulator",
        "1.0.0",
        "1.x",
        "simulator",
        "IoTPlatform",
        ["generic-sensor", "gateway", "access-controller"],
        new HashSet<string>([DriverCapabilities.Poll, DriverCapabilities.Push, DriverCapabilities.Discover, DriverCapabilities.Write, DriverCapabilities.Command, DriverCapabilities.GatewayChildren], StringComparer.Ordinal),
        new HashSet<string>(["virtual"], StringComparer.Ordinal),
        "{\"type\":\"object\",\"additionalProperties\":true}",
        "{\"type\":\"object\",\"additionalProperties\":true}",
        DriverIsolationMode.InProcess,
        new DriverResourceLimits(10_000, 16, 5_000, 8_192),
        typeof(SimulatorDriver).FullName!,
        null,
        null,
        "MIT",
        "community");

    public IPlatformDeviceDriver Create() => new SimulatorDriver(Manifest, _options);
}

public sealed class SimulatorDriver(DriverManifest manifest, SimulatorOptions options) : IPlatformDeviceDriver
{
    private readonly ConcurrentDictionary<string, JsonElement> _values = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private Task? _pushLoop;
    private long _sequence;
    private int _operationCount;
    private bool _started;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_started)
            throw new DriverContractException("driver.simulator.already_started", "Simulator is already started.");

        ValidateOptions();
        _context = context;
        _sink = sink;
        foreach (var point in context.Points)
            _values.TryAdd(point.PointId, DefaultValue(point));
        _started = true;

        await sink.OnConnectionChangedAsync(new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow), cancellationToken);
        if (options.Mode is SimulatorMode.Push or SimulatorMode.Hybrid)
            _pushLoop = RunPushLoopAsync(_lifetime.Token);
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        if (!_started)
            return;

        _lifetime.Cancel();
        if (_pushLoop is not null)
        {
            try
            {
                await _pushLoop.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
        }

        if (_context is not null && _sink is not null)
            await _sink.OnConnectionChangedAsync(new DriverConnectionChange(_context.DeviceId, DriverConnectionStatus.Offline, "stopped", DateTimeOffset.UtcNow), cancellationToken);
        _started = false;
    }

    public async ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken)
    {
        EnsureStarted();
        if (options.Mode is SimulatorMode.Push)
            return new DriverReadResult(false, [], "simulator.poll_disabled", "This simulator instance is configured for push only.");
        await BeforeOperationAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var values = request.Points.Select(point =>
        {
            var value = _values.AddOrUpdate(point.PointId, _ => DefaultValue(point), (_, existing) => NextValue(point, existing));
            return new DriverValue(point.PointId, value, now, DriverDataQuality.Good, Interlocked.Increment(ref _sequence));
        }).ToArray();
        return new DriverReadResult(true, values);
    }

    public async ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        EnsureStarted();
        await BeforeOperationAsync(cancellationToken);
        foreach (var item in request.Items)
            _values[item.Point.PointId] = item.Value.Clone();

        var output = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["affectedCount"] = JsonSerializer.SerializeToElement(request.Items.Count)
        };
        return new DriverOperationResult(true, "Succeeded", output);
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        EnsureStarted();
        if (request.Deadline <= DateTimeOffset.UtcNow)
            return Failure("command.expired", "Command deadline has passed.");
        await BeforeOperationAsync(cancellationToken);

        return request.CommandType switch
        {
            "door.open" => OpenDoor(),
            "face.distribute" => DistributeFaces(request.Parameters),
            "simulator.disconnect" => await DisconnectAsync(cancellationToken),
            _ => Failure("command.unsupported", $"Simulator does not support '{request.CommandType}'.")
        };
    }

    public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        EnsureStarted();
        for (var index = 1; index <= options.ChildDeviceCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var device = new DiscoveredDevice(
                $"{_context!.ExternalId}-io-{index:D3}",
                $"Simulated IO {index:D3}",
                "Child",
                EmptyObject(),
                JsonSerializer.SerializeToElement(new { channel = index }),
                new Dictionary<string, string> { ["simulator.channel"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            await _sink!.OnDiscoveredAsync(device, cancellationToken);
            yield return device;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_started)
            await StopAsync(CancellationToken.None);
        _lifetime.Dispose();
    }

    private async Task RunPushLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(options.PushInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var now = DateTimeOffset.UtcNow;
                var values = _context!.Points.Select(point =>
                {
                    var value = _values.AddOrUpdate(point.PointId, _ => DefaultValue(point), (_, existing) => NextValue(point, existing));
                    return new DriverValue(point.PointId, value, now, DriverDataQuality.Good, Interlocked.Increment(ref _sequence));
                }).ToArray();
                var sequence = Interlocked.Read(ref _sequence);
                await _sink!.OnDataAsync(new DriverPushMessage($"sim-{_context.DeviceId:N}-{sequence}", _context.DeviceId, values, null, null, now), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async ValueTask BeforeOperationAsync(CancellationToken cancellationToken)
    {
        var count = Interlocked.Increment(ref _operationCount);
        if (options.ArtificialLatency is { } latency && latency > TimeSpan.Zero)
            await Task.Delay(latency, cancellationToken);
        if (options.FailEveryOperations > 0 && count % options.FailEveryOperations == 0)
            throw new IOException("Injected simulator communication fault.");
    }

    private DriverOperationResult OpenDoor()
    {
        _values["door.state"] = JsonSerializer.SerializeToElement("open");
        return Success(new Dictionary<string, JsonElement>
        {
            ["accepted"] = JsonSerializer.SerializeToElement(true),
            ["reportedState"] = JsonSerializer.SerializeToElement("open")
        });
    }

    private static DriverOperationResult DistributeFaces(JsonElement parameters)
    {
        var count = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("faces", out var faces) && faces.ValueKind == JsonValueKind.Array
            ? faces.GetArrayLength()
            : 0;
        return Success(new Dictionary<string, JsonElement>
        {
            ["acceptedCount"] = JsonSerializer.SerializeToElement(count),
            ["rejectedCount"] = JsonSerializer.SerializeToElement(0)
        });
    }

    private async ValueTask<DriverOperationResult> DisconnectAsync(CancellationToken cancellationToken)
    {
        await _sink!.OnConnectionChangedAsync(new DriverConnectionChange(_context!.DeviceId, DriverConnectionStatus.Offline, "simulated", DateTimeOffset.UtcNow), cancellationToken);
        return Success(new Dictionary<string, JsonElement> { ["disconnected"] = JsonSerializer.SerializeToElement(true) });
    }

    private static DriverOperationResult Success(IReadOnlyDictionary<string, JsonElement> output)
        => new(true, "Succeeded", output);

    private static DriverOperationResult Failure(string code, string message)
        => new(false, "Failed", new Dictionary<string, JsonElement>(), code, message);

    private JsonElement DefaultValue(DriverPoint point) => point.DataType.ToLowerInvariant() switch
    {
        "boolean" or "bool" => JsonSerializer.SerializeToElement(false),
        "integer" or "int" or "int32" or "int64" => JsonSerializer.SerializeToElement(Math.Abs(HashCode.Combine(options.Seed, point.PointId)) % 100),
        "number" or "double" or "float" or "decimal" => JsonSerializer.SerializeToElement((Math.Abs(HashCode.Combine(options.Seed, point.PointId)) % 3000) / 100.0),
        _ => JsonSerializer.SerializeToElement($"sim-{point.PointId}")
    };

    private static JsonElement NextValue(DriverPoint point, JsonElement current) => point.DataType.ToLowerInvariant() switch
    {
        "boolean" or "bool" => JsonSerializer.SerializeToElement(current.ValueKind != JsonValueKind.True),
        "integer" or "int" or "int32" or "int64" => JsonSerializer.SerializeToElement(current.GetInt64() + 1),
        "number" or "double" or "float" or "decimal" => JsonSerializer.SerializeToElement(Math.Round(current.GetDouble() + 0.1, 3)),
        _ => current.Clone()
    };

    private void EnsureStarted()
    {
        if (!_started)
            throw new DriverContractException("driver.simulator.not_started", "Simulator is not started.");
    }

    private void ValidateOptions()
    {
        if (options.PushInterval < TimeSpan.FromMilliseconds(10))
            throw new DriverContractException("driver.simulator.invalid_interval", "Push interval must be at least 10 ms.");
        if (options.ChildDeviceCount is < 0 or > 10_000)
            throw new DriverContractException("driver.simulator.invalid_child_count", "ChildDeviceCount must be between 0 and 10,000.");
    }

    private static JsonElement EmptyObject() => JsonDocument.Parse("{}").RootElement.Clone();
}
