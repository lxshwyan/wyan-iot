using System.Runtime.CompilerServices;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using S7.Net;
using S7.Net.Types;

namespace IoTPlatform.Adapters.S7;

public sealed class S7Driver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private S7Settings? _settings;
    private Plc? _plc;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.s7.already_started", "S7 driver is already started.");
        _settings = S7Settings.Parse(context.TransportConfig);
        foreach (var point in context.Points)
        {
            S7PointAddress.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.s7.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }
        _context = context;
        _sink = sink;
        try
        {
            await OpenAsync(cancellationToken);
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow), cancellationToken);
        }
        catch (Exception exception)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Faulted, exception.Message, DateTimeOffset.UtcNow), cancellationToken);
            Reset();
            _context = null;
            _sink = null;
            _settings = null;
            _points.Clear();
            throw;
        }
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        var context = _context;
        var sink = _sink;
        Reset();
        _context = null;
        _sink = null;
        _settings = null;
        _points.Clear();
        if (context is not null && sink is not null)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Offline, "stopped", DateTimeOffset.UtcNow), cancellationToken);
        }
    }

    public async ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Points.Count == 0) return new DriverReadResult(true, []);
        await _io.WaitAsync(cancellationToken);
        try
        {
            await EnsureOpenAsync(cancellationToken);
            var values = new List<DriverValue>(request.Points.Count);
            foreach (var point in request.Points)
            {
                var address = S7PointAddress.Parse(point);
                var raw = await _plc!.ReadAsync(address.Variable, cancellationToken);
                values.Add(new DriverValue(point.PointId, address.ToJson(raw), DateTimeOffset.UtcNow, DriverDataQuality.Good));
            }
            return new DriverReadResult(true, values);
        }
        catch (Exception exception) when (exception is PlcException or IOException or global::S7.Net.InvalidDataException or TimeoutException)
        {
            Reset();
            return new DriverReadResult(false, [], "s7.read_failed", exception.Message);
        }
        finally { _io.Release(); }
    }

    public async ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Items.Count == 0) return Success(0);
        await _io.WaitAsync(cancellationToken);
        try
        {
            await EnsureOpenAsync(cancellationToken);
            foreach (var item in request.Items)
            {
                var address = S7PointAddress.Parse(item.Point);
                await _plc!.WriteAsync(address.Variable, address.FromJson(item.Value), cancellationToken);
            }
            return Success(request.Items.Count);
        }
        catch (Exception exception) when (exception is PlcException or IOException or global::S7.Net.InvalidDataException or TimeoutException or DriverContractException or OverflowException)
        {
            Reset();
            return Failure("s7.write_failed", exception.Message);
        }
        finally { _io.Release(); }
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        var context = RequireStarted();
        if (!DriverFunctionMapping.TryResolve(context.DeviceConfig, request, _points, out var point, out var value, out var error))
            return Failure("s7.command_invalid", error!);
        var result = await WriteAsync(new DriverWriteRequest([new DriverWriteItem(point!, value!.Value)]), cancellationToken);
        if (!result.Succeeded) return result;
        var output = new Dictionary<string, JsonElement>(result.Output, StringComparer.Ordinal)
        {
            ["pointId"] = JsonSerializer.SerializeToElement(point!.PointId),
            ["writtenValue"] = value.Value,
        };
        return result with { Output = output, EchoValue = value.Value };
    }

    public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        yield break;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _io.Dispose();
    }

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        var settings = _settings ?? throw new DriverContractException("driver.s7.not_started", "S7 driver is not configured.");
        Reset();
        var plc = new Plc(settings.CpuType, settings.Host, settings.Rack, settings.Slot)
        {
            ReadTimeout = settings.ReadTimeoutMilliseconds,
            WriteTimeout = settings.WriteTimeoutMilliseconds,
        };
        await plc.OpenAsync(cancellationToken);
        _plc = plc;
    }

    private async Task EnsureOpenAsync(CancellationToken cancellationToken)
    {
        if (_plc?.IsConnected == true) return;
        await OpenAsync(cancellationToken);
        if (_context is not null && _sink is not null)
        {
            await _sink.OnConnectionChangedAsync(
                new DriverConnectionChange(_context.DeviceId, DriverConnectionStatus.Online, "reconnected", DateTimeOffset.UtcNow), cancellationToken);
        }
    }

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.s7.not_started", "S7 driver is not started.");

    private void Reset()
    {
        try { _plc?.Close(); } catch (PlcException) { }
        (_plc as IDisposable)?.Dispose();
        _plc = null;
    }

    private static DriverOperationResult Success(int count) => new(
        true, "Succeeded",
        new Dictionary<string, JsonElement> { ["affectedCount"] = JsonSerializer.SerializeToElement(count) });

    private static DriverOperationResult Failure(string code, string message) => new(
        false, "Failed", new Dictionary<string, JsonElement>(), code, message);
}

internal enum S7Encoding { Boolean, Byte, SByte, Int16, UInt16, Int32, UInt32, Float32, Float64 }

internal sealed record S7PointAddress(DriverPoint Point, string Variable, S7Encoding Encoding)
{
    public static S7PointAddress Parse(DriverPoint point)
    {
        var separator = point.Address.LastIndexOf(':');
        var variable = separator > 0 ? point.Address[..separator] : point.Address;
        var encodingText = separator > 0 ? point.Address[(separator + 1)..] : null;
        try { _ = DataItem.FromAddress(variable); }
        catch (Exception exception) when (exception is ArgumentException or FormatException or global::S7.Net.InvalidAddressException)
        {
            throw new DriverContractException("s7.address_invalid", $"Point '{point.PointId}' has an invalid S7 address: {exception.Message}");
        }
        var encoding = encodingText?.ToLowerInvariant() switch
        {
            null or "" => DefaultEncoding(point),
            "bool" or "boolean" => S7Encoding.Boolean,
            "byte" or "uint8" => S7Encoding.Byte,
            "sbyte" or "int8" => S7Encoding.SByte,
            "int16" or "short" => S7Encoding.Int16,
            "uint16" or "word" => S7Encoding.UInt16,
            "int32" or "dint" => S7Encoding.Int32,
            "uint32" or "dword" => S7Encoding.UInt32,
            "float32" or "real" => S7Encoding.Float32,
            "float64" or "lreal" => S7Encoding.Float64,
            _ => throw new DriverContractException("s7.encoding_invalid", $"Point '{point.PointId}' has an unsupported S7 encoding."),
        };
        return new S7PointAddress(point, variable, encoding);
    }

    public JsonElement ToJson(object? raw)
    {
        if (raw is null) return JsonSerializer.SerializeToElement<object?>(null);
        return Encoding switch
        {
            S7Encoding.Boolean => JsonSerializer.SerializeToElement(Convert.ToBoolean(raw)),
            S7Encoding.Byte => JsonSerializer.SerializeToElement(Convert.ToByte(raw)),
            S7Encoding.SByte => JsonSerializer.SerializeToElement(unchecked((sbyte)Convert.ToByte(raw))),
            S7Encoding.Int16 => JsonSerializer.SerializeToElement(unchecked((short)Convert.ToUInt16(raw))),
            S7Encoding.UInt16 => JsonSerializer.SerializeToElement(Convert.ToUInt16(raw)),
            S7Encoding.Int32 => JsonSerializer.SerializeToElement(unchecked((int)Convert.ToUInt32(raw))),
            S7Encoding.UInt32 => JsonSerializer.SerializeToElement(Convert.ToUInt32(raw)),
            S7Encoding.Float32 => JsonSerializer.SerializeToElement(raw is float value ? value : BitConverter.Int32BitsToSingle(unchecked((int)Convert.ToUInt32(raw)))),
            S7Encoding.Float64 => JsonSerializer.SerializeToElement(Convert.ToDouble(raw)),
            _ => throw new DriverContractException("s7.value_invalid", "Unsupported S7 value encoding."),
        };
    }

    public object FromJson(JsonElement value) => Encoding switch
    {
        S7Encoding.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        S7Encoding.Byte when value.TryGetByte(out var result) => result,
        S7Encoding.SByte when value.TryGetSByte(out var result) => result,
        S7Encoding.Int16 when value.TryGetInt16(out var result) => result,
        S7Encoding.UInt16 when value.TryGetUInt16(out var result) => result,
        S7Encoding.Int32 when value.TryGetInt32(out var result) => result,
        S7Encoding.UInt32 when value.TryGetUInt32(out var result) => result,
        S7Encoding.Float32 when value.TryGetSingle(out var result) && float.IsFinite(result) => result,
        S7Encoding.Float64 when value.TryGetDouble(out var result) && double.IsFinite(result) => result,
        _ => throw new DriverContractException("s7.value_invalid", $"Point '{Point.PointId}' value does not match {Encoding}."),
    };

    private static S7Encoding DefaultEncoding(DriverPoint point)
    {
        if (point.Address.Contains('X', StringComparison.OrdinalIgnoreCase)) return S7Encoding.Boolean;
        return point.DataType.ToLowerInvariant() switch
        {
            "boolean" => S7Encoding.Boolean,
            "integer" or "enumeration" => S7Encoding.Int32,
            "decimal" => S7Encoding.Float32,
            _ => throw new DriverContractException("s7.encoding_required", $"Point '{point.PointId}' requires an explicit primitive encoding suffix."),
        };
    }
}

internal sealed record S7Settings(
    string Host,
    CpuType CpuType,
    short Rack,
    short Slot,
    int ReadTimeoutMilliseconds,
    int WriteTimeoutMilliseconds)
{
    public static S7Settings Parse(JsonElement transport)
    {
        if (transport.ValueKind != JsonValueKind.Object
            || !transport.TryGetProperty("host", out var hostValue)
            || hostValue.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(hostValue.GetString()))
            throw new DriverContractException("s7.host_required", "transportConfig.host is required.");
        if (!transport.TryGetProperty("cpuType", out var cpuValue)
            || cpuValue.ValueKind != JsonValueKind.String
            || !Enum.TryParse<CpuType>(cpuValue.GetString(), false, out var cpuType))
            throw new DriverContractException("s7.cpu_type_invalid", "transportConfig.cpuType is required and must be a supported S7 family.");
        return new S7Settings(
            hostValue.GetString()!.Trim(),
            cpuType,
            checked((short)Integer(transport, "rack", 0, 0, 7)),
            checked((short)Integer(transport, "slot", cpuType is CpuType.S7300 or CpuType.S7400 ? 2 : 0, 0, 31)),
            Integer(transport, "readTimeoutMs", 5_000, 100, 60_000),
            Integer(transport, "writeTimeoutMs", 5_000, 100, 60_000));
    }

    private static int Integer(JsonElement source, string name, int fallback, int min, int max)
    {
        if (!source.TryGetProperty(name, out var property)) return fallback;
        if (!property.TryGetInt32(out var value) || value < min || value > max)
            throw new DriverContractException("s7.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }
}
