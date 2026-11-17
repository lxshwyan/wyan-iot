using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using System.IO.BACnet;

namespace IoTPlatform.Adapters.Bacnet;

public sealed class BacnetDriver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<uint, BacnetDiscovery> _discovered = new();
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private BacnetSettings? _settings;
    private BacnetClient? _client;
    private BacnetAddress? _remoteAddress;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.bacnet.already_started", "BACnet driver is already started.");
        _settings = BacnetSettings.Parse(context.TransportConfig, context.DeviceConfig);
        foreach (var point in context.Points)
        {
            BacnetPointAddress.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.bacnet.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }
        _context = context;
        _sink = sink;
        try
        {
            Open();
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
        _discovered.Clear();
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
            EnsureOpen();
            var values = new List<DriverValue>(request.Points.Count);
            foreach (var point in request.Points)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var address = BacnetPointAddress.Parse(point);
                var found = _client!.ReadPropertyRequest(
                    _remoteAddress!, address.ObjectId, address.PropertyId, out var result);
                if (!found || result.Count == 0)
                    throw new IOException($"BACnet device did not return point '{point.PointId}'.");
                values.Add(new DriverValue(
                    point.PointId,
                    BacnetJson.Serialize(result.Count == 1 ? result[0].Value : result.Select(item => item.Value).ToArray()),
                    DateTimeOffset.UtcNow,
                    DriverDataQuality.Good));
            }
            return new DriverReadResult(true, values);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or InvalidOperationException)
        {
            return new DriverReadResult(false, [], "bacnet.read_failed", exception.Message);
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
            EnsureOpen();
            foreach (var item in request.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var address = BacnetPointAddress.Parse(item.Point);
                var value = BacnetJson.Deserialize(item.Value, address.ValueType);
                var succeeded = _client!.WritePropertyRequest(
                    _remoteAddress!,
                    address.ObjectId,
                    address.PropertyId,
                    [new BacnetValue(value)],
                    _settings!.WritePriority);
                if (!succeeded)
                    throw new IOException($"BACnet device rejected point '{item.Point.PointId}'.");
            }
            return Success(request.Items.Count);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or InvalidOperationException or DriverContractException or OverflowException)
        {
            return Failure("bacnet.write_failed", exception.Message);
        }
        finally { _io.Release(); }
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        var context = RequireStarted();
        if (!DriverFunctionMapping.TryResolve(context.DeviceConfig, request, _points, out var point, out var value, out var error))
            return Failure("bacnet.command_invalid", error!);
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
        RequireStarted();
        EnsureOpen();
        _discovered.Clear();
        _client!.WhoIs();
        await Task.Delay(_settings!.DiscoveryWindowMilliseconds, cancellationToken);
        foreach (var item in _discovered.Values.OrderBy(item => item.DeviceId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var transport = JsonSerializer.SerializeToElement(new
            {
                localPort = _settings.LocalPort,
                localAddress = _settings.LocalAddress,
                timeoutMs = _settings.TimeoutMilliseconds,
                retries = _settings.Retries,
            });
            var device = JsonSerializer.SerializeToElement(new
            {
                address = item.Address.ToString(),
                deviceId = item.DeviceId,
                writePriority = _settings.WritePriority,
            });
            var discovered = new DiscoveredDevice(
                $"bacnet-{item.DeviceId}",
                $"BACnet Device {item.DeviceId}",
                "Device",
                transport,
                device,
                new Dictionary<string, string>
                {
                    ["deviceId"] = item.DeviceId.ToString(CultureInfo.InvariantCulture),
                    ["vendorId"] = item.VendorId.ToString(CultureInfo.InvariantCulture),
                    ["address"] = item.Address.ToString(),
                });
            await _sink!.OnDiscoveredAsync(discovered, cancellationToken);
            yield return discovered;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _io.Dispose();
    }

    private void Open()
    {
        var settings = _settings ?? throw new DriverContractException("driver.bacnet.not_started", "BACnet driver is not configured.");
        Reset();
        var transport = string.IsNullOrWhiteSpace(settings.LocalAddress)
            ? new BacnetIpUdpProtocolTransport(settings.LocalPort)
            : new BacnetIpUdpProtocolTransport(settings.LocalPort, localEndpointIp: settings.LocalAddress);
        var client = new BacnetClient(transport)
        {
            Timeout = settings.TimeoutMilliseconds,
            Retries = settings.Retries,
            WritePriority = settings.WritePriority,
        };
        client.OnIam += OnIam;
        client.Start();
        _client = client;
        _remoteAddress = new BacnetAddress(BacnetAddressTypes.IP, settings.RemoteAddress);
    }

    private void EnsureOpen()
    {
        if (_client is not null && _remoteAddress is not null) return;
        Open();
    }

    private void OnIam(BacnetClient sender, BacnetAddress address, uint deviceId, uint maxApdu, BacnetSegmentations segmentation, ushort vendorId)
        => _discovered[deviceId] = new BacnetDiscovery(deviceId, vendorId, address);

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.bacnet.not_started", "BACnet driver is not started.");

    private void Reset()
    {
        if (_client is not null)
        {
            _client.OnIam -= OnIam;
            _client.Dispose();
        }
        _client = null;
        _remoteAddress = null;
    }

    private static DriverOperationResult Success(int count) => new(
        true, "Succeeded",
        new Dictionary<string, JsonElement> { ["affectedCount"] = JsonSerializer.SerializeToElement(count) });

    private static DriverOperationResult Failure(string code, string message) => new(
        false, "Failed", new Dictionary<string, JsonElement>(), code, message);

    private sealed record BacnetDiscovery(uint DeviceId, ushort VendorId, BacnetAddress Address);
}

internal enum BacnetValueType { Auto, Boolean, Signed, Unsigned, Real, Double, String }

internal sealed record BacnetPointAddress(
    DriverPoint Point,
    BacnetObjectId ObjectId,
    BacnetPropertyIds PropertyId,
    uint ArrayIndex,
    BacnetValueType ValueType)
{
    public static BacnetPointAddress Parse(DriverPoint point)
    {
        var parts = point.Address.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 3 or > 5 || !uint.TryParse(parts[1], out var instanceId) || instanceId > 4_194_303)
            throw new DriverContractException("bacnet.address_invalid", $"Point '{point.PointId}' must use object-type:instance:property[:array-index][:value-type].");
        var objectType = ParseEnum<BacnetObjectTypes>(parts[0], "OBJECT_", point.PointId, "object type");
        var propertyId = ParseEnum<BacnetPropertyIds>(parts[2], "PROP_", point.PointId, "property");
        var arrayIndex = uint.MaxValue;
        string? valueTypeText = null;
        if (parts.Length == 4)
        {
            if (uint.TryParse(parts[3], out var parsedIndex)) arrayIndex = parsedIndex;
            else valueTypeText = parts[3];
        }
        else if (parts.Length == 5)
        {
            if (!uint.TryParse(parts[3], out arrayIndex))
                throw new DriverContractException("bacnet.array_index_invalid", $"Point '{point.PointId}' array index must be unsigned.");
            valueTypeText = parts[4];
        }
        if (arrayIndex != uint.MaxValue)
            throw new DriverContractException("bacnet.array_index_unsupported", $"Point '{point.PointId}' uses an array index; this connector currently accepts scalar properties only.");
        var valueType = valueTypeText?.ToLowerInvariant() switch
        {
            null => DefaultType(point),
            "auto" => BacnetValueType.Auto,
            "bool" or "boolean" => BacnetValueType.Boolean,
            "signed" or "integer" => BacnetValueType.Signed,
            "unsigned" => BacnetValueType.Unsigned,
            "real" or "float32" => BacnetValueType.Real,
            "double" or "float64" => BacnetValueType.Double,
            "string" => BacnetValueType.String,
            _ => throw new DriverContractException("bacnet.value_type_invalid", $"Point '{point.PointId}' has an unsupported BACnet value type."),
        };
        return new BacnetPointAddress(point, new BacnetObjectId(objectType, instanceId), propertyId, arrayIndex, valueType);
    }

    private static T ParseEnum<T>(string value, string prefix, string pointId, string description) where T : struct, Enum
    {
        if (uint.TryParse(value, out var numeric)) return (T)Enum.ToObject(typeof(T), numeric);
        var normalized = prefix + value.Replace('-', '_').ToUpperInvariant();
        return Enum.TryParse<T>(normalized, false, out var parsed)
            ? parsed
            : throw new DriverContractException("bacnet.address_invalid", $"Point '{pointId}' has unsupported {description} '{value}'.");
    }

    private static BacnetValueType DefaultType(DriverPoint point) => point.DataType.ToLowerInvariant() switch
    {
        "boolean" => BacnetValueType.Boolean,
        "integer" or "enumeration" => BacnetValueType.Signed,
        "decimal" => BacnetValueType.Real,
        "string" => BacnetValueType.String,
        _ => BacnetValueType.Auto,
    };
}

internal sealed record BacnetSettings(
    int LocalPort,
    string? LocalAddress,
    int TimeoutMilliseconds,
    int Retries,
    int DiscoveryWindowMilliseconds,
    string RemoteAddress,
    uint? DeviceId,
    byte WritePriority)
{
    public static BacnetSettings Parse(JsonElement transport, JsonElement device)
    {
        if (device.ValueKind != JsonValueKind.Object
            || !device.TryGetProperty("address", out var addressValue)
            || addressValue.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(addressValue.GetString()))
            throw new DriverContractException("bacnet.address_required", "deviceConfig.address is required.");
        return new BacnetSettings(
            Integer(transport, "localPort", 0xBAC0, 1, 65_535),
            Text(transport, "localAddress"),
            Integer(transport, "timeoutMs", 2_000, 100, 60_000),
            Integer(transport, "retries", 3, 1, 10),
            Integer(transport, "discoveryWindowMs", 2_000, 100, 30_000),
            addressValue.GetString()!.Trim(),
            OptionalUInt(device, "deviceId", 0, 4_194_303),
            checked((byte)Integer(device, "writePriority", 8, 1, 16)));
    }

    private static int Integer(JsonElement source, string name, int fallback, int min, int max)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(name, out var property)) return fallback;
        if (!property.TryGetInt32(out var value) || value < min || value > max)
            throw new DriverContractException("bacnet.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }

    private static uint? OptionalUInt(JsonElement source, string name, uint min, uint max)
    {
        if (!source.TryGetProperty(name, out var property)) return null;
        if (!property.TryGetUInt32(out var value) || value < min || value > max)
            throw new DriverContractException("bacnet.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }

    private static string? Text(JsonElement source, string name)
        => source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim()
            : null;
}

internal static class BacnetJson
{
    public static JsonElement Serialize(object? value) => value switch
    {
        null => JsonSerializer.SerializeToElement<object?>(null),
        bool typed => JsonSerializer.SerializeToElement(typed),
        byte typed => JsonSerializer.SerializeToElement(typed),
        sbyte typed => JsonSerializer.SerializeToElement(typed),
        short typed => JsonSerializer.SerializeToElement(typed),
        ushort typed => JsonSerializer.SerializeToElement(typed),
        int typed => JsonSerializer.SerializeToElement(typed),
        uint typed => JsonSerializer.SerializeToElement(typed),
        long typed => JsonSerializer.SerializeToElement(typed),
        ulong typed => JsonSerializer.SerializeToElement(typed),
        float typed when float.IsFinite(typed) => JsonSerializer.SerializeToElement(typed),
        double typed when double.IsFinite(typed) => JsonSerializer.SerializeToElement(typed),
        string typed => JsonSerializer.SerializeToElement(typed),
        DateTime typed => JsonSerializer.SerializeToElement(typed),
        object?[] typed => JsonSerializer.SerializeToElement(typed.Select(item => Serialize(item)).ToArray()),
        _ => JsonSerializer.SerializeToElement(Convert.ToString(value, CultureInfo.InvariantCulture)),
    };

    public static object Deserialize(JsonElement value, BacnetValueType type) => type switch
    {
        BacnetValueType.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        BacnetValueType.Signed when value.TryGetInt64(out var result) => result,
        BacnetValueType.Unsigned when value.TryGetUInt64(out var result) => result,
        BacnetValueType.Real when value.TryGetSingle(out var result) && float.IsFinite(result) => result,
        BacnetValueType.Double when value.TryGetDouble(out var result) && double.IsFinite(result) => result,
        BacnetValueType.String when value.ValueKind == JsonValueKind.String => value.GetString() ?? string.Empty,
        BacnetValueType.Auto => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number when value.TryGetDouble(out var number) && double.IsFinite(number) => number,
            JsonValueKind.String => value.GetString() ?? string.Empty,
            _ => throw new DriverContractException("bacnet.value_invalid", "BACnet value must be a scalar JSON value."),
        },
        _ => throw new DriverContractException("bacnet.value_invalid", $"BACnet value does not match {type}."),
    };
}
