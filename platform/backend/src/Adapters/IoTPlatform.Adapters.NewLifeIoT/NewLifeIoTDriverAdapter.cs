using System.Collections;
using System.Runtime.CompilerServices;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using NewLife.IoT;
using NewLife.IoT.Drivers;
using NewLife.IoT.Models;
using NewLife.IoT.ThingModels;
using NewLife.IoT.ThingSpecification;
using PlatformDriver = IoTPlatform.BuildingBlocks.Drivers.IPlatformDeviceDriver;

namespace IoTPlatform.Adapters.NewLifeIoT;

/// <summary>
/// Keeps NewLife.IoT behind the platform-owned driver contract. A factory may translate the
/// platform's split transport/device configuration into the parameter document expected by a
/// concrete NewLife driver.
/// </summary>
public sealed class NewLifeIoTDriverFactory(
    DriverManifest manifest,
    Func<IDriver> factory,
    Func<DriverStartContext, string?>? parameterFactory = null) : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = manifest;

    public PlatformDriver Create() => new NewLifeIoTDriverAdapter(Manifest, factory(), parameterFactory);
}

public sealed class NewLifeIoTDriverAdapter(
    DriverManifest manifest,
    IDriver driver,
    Func<DriverStartContext, string?>? parameterFactory = null) : PlatformDriver, IPlatformDriverDiagnostics
{
    private readonly Dictionary<string, PointModel> _points = new(StringComparer.Ordinal);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private INode? _node;
    private NewLifeDeviceBridge? _device;
    private long _pushSequence;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_node is not null)
            throw new DriverContractException("driver.newlife.already_started", "NewLife.IoT driver is already started.");
        if (context.Points.Select(point => point.PointId).Distinct(StringComparer.Ordinal).Count() != context.Points.Count)
            throw new DriverContractException("driver.newlife.duplicate_point", "Point identifiers must be unique within a driver instance.");

        _context = context;
        _sink = sink;
        _points.Clear();
        foreach (var point in context.Points)
            _points.Add(point.PointId, ToNewLifePoint(point));

        _device = new NewLifeDeviceBridge(context, sink, _points, NextMessageId)
        {
            Specification = BuildSpecification(driver.GetSpecification(), context)
        };
        driver.DataReceived += OnDataReceived;

        try
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Connecting, null, DateTimeOffset.UtcNow),
                cancellationToken);

            var serializedParameter = parameterFactory?.Invoke(context)
                ?? (context.TransportConfig.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    ? null
                    : context.TransportConfig.GetRawText());
            var parameter = driver.CreateParameter(serializedParameter);
            _node = await driver.OpenAsync(_device, parameter, cancellationToken);
            _node.Driver ??= driver;
            _node.Device ??= _device;
            _node.Parameter ??= parameter;

            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow),
                cancellationToken);
        }
        catch (Exception exception)
        {
            driver.DataReceived -= OnDataReceived;
            _node = null;
            _device = null;
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Faulted, exception.Message, DateTimeOffset.UtcNow),
                CancellationToken.None);
            _context = null;
            _sink = null;
            throw;
        }
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        driver.DataReceived -= OnDataReceived;
        var node = _node;
        var context = _context;
        var sink = _sink;
        _node = null;
        _device = null;
        _context = null;
        _sink = null;

        if (node is not null)
            await driver.CloseAsync(node, cancellationToken);
        if (context is not null && sink is not null)
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Offline, "stopped", DateTimeOffset.UtcNow),
                cancellationToken);
    }

    public async ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken)
    {
        var points = request.Points.Select(ResolvePoint).Cast<IPoint>().ToArray();
        var node = RequireNode();
        var result = await driver.ReadAsync(node, points, cancellationToken);
        if (result.IsSuccess && !HasCompleteResult(result, points.Length))
            result = await driver.ReadAsync(node, points, cancellationToken);
        if (result.IsSuccess && !HasCompleteResult(result, points.Length))
            return IncompleteReadResult(result, points.Length);
        return ToPlatformResult(result);
    }

    public async ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        var writes = request.Items
            .Select(item => new WriteRequest(ResolvePoint(item.Point), JsonToObject(item.Value)))
            .ToArray();
        var result = await driver.WriteAsync(RequireNode(), writes, cancellationToken);
        return new DriverOperationResult(
            result.IsSuccess,
            result.IsSuccess ? "Succeeded" : "Failed",
            new Dictionary<string, JsonElement>
            {
                ["affectedCount"] = JsonSerializer.SerializeToElement(result.AffectedCount)
            },
            result.IsSuccess ? null : result.Code.ToString(),
            result.Message,
            result.EchoValue is null ? null : ToJson(result.EchoValue),
            result.RequestBytes,
            result.ResponseBytes);
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        if (TryResolveMappedWrite(request, out var point, out var value, out var mappingError))
        {
            if (mappingError is not null)
                return Failure("newlife.command_mapping_invalid", mappingError);

            var writeResult = await WriteAsync(
                new DriverWriteRequest([new DriverWriteItem(point!, value!.Value)]),
                cancellationToken);
            if (!writeResult.Succeeded)
                return writeResult;

            var output = new Dictionary<string, JsonElement>(writeResult.Output, StringComparer.Ordinal)
            {
                ["pointId"] = JsonSerializer.SerializeToElement(point!.PointId),
                ["writtenValue"] = value.Value
            };
            return writeResult with { Output = output, EchoValue = value.Value };
        }

        var parameters = request.Parameters.ValueKind == JsonValueKind.Object
            ? request.Parameters.EnumerateObject().ToDictionary(
                property => property.Name,
                property => JsonToObject(property.Value),
                StringComparer.Ordinal)
            : new Dictionary<string, object?>(StringComparer.Ordinal);
        var control = ControlRequest.Create(request.CommandType, parameters);
        control["IdempotencyKey"] = request.IdempotencyKey;
        control["Deadline"] = request.Deadline;

        try
        {
            var result = await driver.ControlAsync(RequireNode(), control, cancellationToken);
            var output = result.OutputParameters.ToDictionary(pair => pair.Key, pair => ToJson(pair.Value), StringComparer.Ordinal);
            foreach (var pair in result.Items)
                output[$"metadata.{pair.Key}"] = ToJson(pair.Value);
            return new DriverOperationResult(
                result.IsSuccess,
                result.IsSuccess ? "Succeeded" : "Failed",
                output,
                result.IsSuccess ? null : result.Code.ToString(),
                result.Message);
        }
        catch (NotImplementedException)
        {
            return Failure(
                "newlife.command_unsupported",
                $"Driver '{Manifest.DriverId}' does not implement function '{request.CommandType}'. Configure deviceConfig.functionMappings for point writes or use a driver service.");
        }
    }

    public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (driver is not IDiscoverableDriver discoverable)
            yield break;

        var devices = await discoverable.DiscoverAsync([], cancellationToken);
        foreach (var device in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(device.Code))
                continue;
            yield return ToDiscoveredDevice(device, "online");
        }
    }

    public void SetDiagnostics(bool enabled)
    {
        if (driver is DriverBase driverBase)
            driverBase.Diagnostics = enabled;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        if (driver is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync();
        else if (driver is IDisposable disposable)
            disposable.Dispose();
    }

    private void OnDataReceived(object? sender, DriverDataEventArgs args)
    {
        var context = _context;
        var sink = _sink;
        if (context is null || sink is null || !ReferenceEquals(args.Node, _node))
            return;

        var platform = ToPlatformResult(args.Result);
        var message = new DriverPushMessage(
            NextMessageId("driver"),
            context.DeviceId,
            platform.Values,
            null,
            null,
            ToUtc(args.Timestamp));
        // NewLife raises a synchronous event. The runtime owns a bounded channel, so waiting
        // here applies backpressure rather than silently dropping a device message.
        sink.OnDataAsync(message, CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    private DriverReadResult ToPlatformResult(ReadResult result)
    {
        var values = new List<DriverValue>(result.Points.Length);
        for (var index = 0; index < result.Points.Length; index++)
        {
            var pointId = _points.FirstOrDefault(pair => ReferenceEquals(pair.Value, result.Points[index])).Key
                ?? result.Points[index].Name
                ?? result.Points[index].Address
                ?? $"point-{index}";
            var value = index < result.Values.Length ? result.Values[index] : null;
            values.Add(new DriverValue(pointId, ToJson(value), ToUtc(result.Timestamp), MapQuality(result.Quality)));
        }

        return new DriverReadResult(
            result.IsSuccess,
            values,
            result.IsSuccess ? null : result.Code.ToString(),
            result.Message,
            result.RequestBytes,
            result.ResponseBytes,
            result.Items.ToDictionary(pair => pair.Key, pair => ToJson(pair.Value), StringComparer.Ordinal));
    }

    private static bool HasCompleteResult(ReadResult result, int expectedCount)
        => result.Points.Length == expectedCount && result.Values.Length == expectedCount;

    private static DriverReadResult IncompleteReadResult(ReadResult result, int expectedCount)
        => new(
            false,
            [],
            "newlife.read_incomplete",
            $"NewLife driver returned {result.Values.Length} values for {expectedCount} requested points after one retry.",
            result.RequestBytes,
            result.ResponseBytes,
            result.Items.ToDictionary(pair => pair.Key, pair => ToJson(pair.Value), StringComparer.Ordinal));

    private bool TryResolveMappedWrite(
        DriverCommandRequest request,
        out DriverPoint? point,
        out JsonElement? value,
        out string? error)
    {
        point = null;
        value = null;
        error = null;
        var config = _context?.DeviceConfig;
        if (config is null
            || config.Value.ValueKind != JsonValueKind.Object
            || !config.Value.TryGetProperty("functionMappings", out var functionMappings)
            || functionMappings.ValueKind != JsonValueKind.Object
            || !functionMappings.TryGetProperty(request.CommandType, out var mapping))
            return false;

        if (mapping.ValueKind != JsonValueKind.Object
            || !mapping.TryGetProperty("pointId", out var pointIdValue)
            || pointIdValue.ValueKind != JsonValueKind.String)
        {
            error = "Command mapping must contain a pointId.";
            return true;
        }

        var pointId = pointIdValue.GetString() ?? string.Empty;
        point = _context!.Points.FirstOrDefault(candidate => candidate.PointId == pointId);
        if (point is null)
        {
            error = $"Command mapping references unknown point '{pointId}'.";
            return true;
        }

        if (mapping.TryGetProperty("value", out var fixedValue))
        {
            value = fixedValue.Clone();
            return true;
        }

        var parameterName = mapping.TryGetProperty("valueParameter", out var parameterValue)
            && parameterValue.ValueKind == JsonValueKind.String
            ? parameterValue.GetString() ?? "value"
            : "value";
        if (request.Parameters.ValueKind != JsonValueKind.Object
            || !request.Parameters.TryGetProperty(parameterName, out var suppliedValue))
        {
            error = $"Command parameter '{parameterName}' is required.";
            return true;
        }

        value = suppliedValue.Clone();
        return true;
    }

    private PointModel ResolvePoint(DriverPoint point)
    {
        if (_points.TryGetValue(point.PointId, out var existing))
            return existing;
        var created = ToNewLifePoint(point);
        _points[point.PointId] = created;
        return created;
    }

    private INode RequireNode()
        => _node ?? throw new DriverContractException("driver.newlife.not_started", "NewLife.IoT driver is not started.");

    private string NextMessageId(string source)
        => $"newlife-{source}-{_context?.DeviceId:N}-{Interlocked.Increment(ref _pushSequence)}";

    private static ThingSpec BuildSpecification(ThingSpec? source, DriverStartContext context)
    {
        var sourceProperties = source?.Properties?.ToDictionary(item => item.Id ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, PropertySpec>(StringComparer.OrdinalIgnoreCase);
        var order = ResolveByteOrder(context.DeviceConfig);
        var properties = context.Points.Select(point =>
        {
            if (sourceProperties.TryGetValue(point.PointId, out var existing))
                return existing;
            var property = PropertySpec.Create(point.PointId, point.PointId, MapType(point.DataType, point.Length), point.Length, point.Address);
            property.DataType ??= new TypeSpec();
            property.DataType.Specs ??= new DataSpecs();
            property.DataType.Specs.Order = order;
            return property;
        }).ToArray();

        return new ThingSpec
        {
            Schema = source?.Schema ?? "http://iot.feifan.link/schema.json",
            Profile = source?.Profile ?? new Profile { Version = "1.0", ProductKey = context.ProfileVersionId.ToString("N") },
            Properties = properties,
            Events = source?.Events,
            Services = source?.Services
        };
    }

    private static ByteOrder ResolveByteOrder(JsonElement config)
    {
        var byteOrder = ReadString(config, "byteOrder", "BigEndian");
        var wordOrder = ReadString(config, "wordOrder", "BigEndian");
        return (byteOrder, wordOrder) switch
        {
            ("LittleEndian", "LittleEndian") => ByteOrder.DCBA,
            ("LittleEndian", _) => ByteOrder.BADC,
            (_, "LittleEndian") => ByteOrder.CDAB,
            _ => ByteOrder.ABCD
        };
    }

    private static string MapType(string type, int length) => type.Trim().ToLowerInvariant() switch
    {
        "bool" or "boolean" => "bool",
        "byte" or "uint8" => "byte",
        "sbyte" or "int8" => "sbyte",
        "short" or "int16" => "short",
        "ushort" or "uint16" => "ushort",
        "long" or "int64" or "timestamp" => "long",
        "ulong" or "uint64" => "ulong",
        "float" or "single" => "float",
        "double" or "decimal" => length > 4 ? "double" : "float",
        "string" or "text" or "object" or "json" => "string",
        _ => length switch { <= 1 => "byte", 2 => "short", >= 8 => "long", _ => "int" }
    };

    private static PointModel ToNewLifePoint(DriverPoint point) => new()
    {
        Name = point.PointId,
        Address = point.Address,
        Type = MapType(point.DataType, point.Length),
        Length = point.Length
    };

    private static DriverDataQuality MapQuality(DataQuality quality) => quality switch
    {
        DataQuality.Good => DriverDataQuality.Good,
        DataQuality.Uncertain => DriverDataQuality.Uncertain,
        DataQuality.BadNotConnected => DriverDataQuality.NotConnected,
        DataQuality.BadTimeout => DriverDataQuality.Timeout,
        DataQuality.BadChecksumError => DriverDataQuality.ChecksumError,
        DataQuality.BadProtocolError => DriverDataQuality.ProtocolError,
        _ => DriverDataQuality.Bad
    };

    private static object? JsonToObject(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDouble(out var number) => number,
        _ => JsonSerializer.Deserialize<object>(value.GetRawText())
    };

    private static JsonElement ToJson(object? value)
    {
        if (value is null)
            return JsonSerializer.SerializeToElement<object?>(null);
        if (value is JsonElement json)
            return json.Clone();
        return JsonSerializer.SerializeToElement(value, value.GetType());
    }

    private static DateTimeOffset ToUtc(DateTime value)
        => new(value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime());

    private static string ReadString(JsonElement value, string name, string fallback)
        => value.ValueKind == JsonValueKind.Object
           && value.TryGetProperty(name, out var property)
           && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? fallback
            : fallback;

    private static DriverOperationResult Failure(string code, string message)
        => new(false, "Failed", new Dictionary<string, JsonElement>(), code, message);

    private static DiscoveredDevice ToDiscoveredDevice(IDeviceInfo device, string status)
    {
        var deviceConfig = device is DeviceInfo info && !string.IsNullOrWhiteSpace(info.Parameter)
            ? ParseObjectOrEmpty(info.Parameter)
            : EmptyObject();
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["newlife.productCode"] = device.ProductCode ?? string.Empty,
            ["newlife.status"] = status
        };
        if (device is DeviceInfo details && !string.IsNullOrWhiteSpace(details.Protocol))
            metadata["newlife.protocol"] = details.Protocol;
        return new DiscoveredDevice(device.Code, device.Name ?? device.Code, "Device", EmptyObject(), deviceConfig, metadata);
    }

    private static JsonElement ParseObjectOrEmpty(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : EmptyObject();
        }
        catch (JsonException)
        {
            return EmptyObject();
        }
    }

    private static JsonElement EmptyObject() => JsonSerializer.SerializeToElement(new Dictionary<string, object?>());

    private sealed class NewLifeDeviceBridge(
        DriverStartContext context,
        IDriverDataSink sink,
        IReadOnlyDictionary<string, PointModel> points,
        Func<string, string> nextMessageId) : IDevice
    {
        private readonly Dictionary<string, object?> _pendingData = new(StringComparer.Ordinal);

        public string Code { get; set; } = context.ExternalId;
        public IDictionary<string, object?> Properties { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);
        public ThingSpec? Specification { get; set; }
        public IPoint[]? Points { get; set; } = points.Values.Cast<IPoint>().ToArray();
        public IDictionary<string, Delegate> Services { get; } = new Dictionary<string, Delegate>(StringComparer.Ordinal);

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task<IDeviceInfo[]> SetOnlineAsync(IDeviceInfo[] devices, CancellationToken cancellationToken = default)
        {
            foreach (var device in devices.Where(device => !string.IsNullOrWhiteSpace(device.Code)))
            {
                if (device.Code.Equals(Code, StringComparison.Ordinal))
                    await sink.OnConnectionChangedAsync(
                        new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow),
                        cancellationToken);
                else
                    await sink.OnDiscoveredAsync(ToDiscoveredDevice(device, "online"), cancellationToken);
            }
            return devices;
        }

        public async Task<IDeviceInfo[]> SetOfflineAsync(string[] devices, CancellationToken cancellationToken = default)
        {
            foreach (var code in devices.Where(code => !string.IsNullOrWhiteSpace(code)))
            {
                if (code.Equals(Code, StringComparison.Ordinal))
                    await sink.OnConnectionChangedAsync(
                        new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Offline, "reported by driver", DateTimeOffset.UtcNow),
                        cancellationToken);
                else
                    await sink.OnDiscoveredAsync(
                        new DiscoveredDevice(code, code, "Device", EmptyObject(), EmptyObject(), new Dictionary<string, string> { ["newlife.status"] = "offline" }),
                        cancellationToken);
            }
            return [];
        }

        public async Task<int> PostPropertyAsync(string deviceCode, object items, CancellationToken cancellationToken = default)
        {
            if (!await EnsureKnownDeviceAsync(deviceCode, cancellationToken))
                return 0;
            var values = FlattenProperties(items)
                .Where(pair => points.ContainsKey(pair.Key))
                .Select(pair => new DriverValue(pair.Key, ToJson(pair.Value), DateTimeOffset.UtcNow, DriverDataQuality.Good))
                .ToArray();
            if (values.Length == 0)
                return 0;
            foreach (var value in values)
                Properties[value.PointId] = JsonToObject(value.Value);
            await sink.OnDataAsync(
                new DriverPushMessage(nextMessageId("property"), context.DeviceId, values, null, null, DateTimeOffset.UtcNow),
                cancellationToken);
            return values.Length;
        }

        public async Task<int> PostDataAsync(string deviceCode, DataModel[] items, CancellationToken cancellationToken = default)
        {
            if (!await EnsureKnownDeviceAsync(deviceCode, cancellationToken))
                return 0;
            var values = items
                .Where(item => !string.IsNullOrWhiteSpace(item.Name) && points.ContainsKey(item.Name))
                .Select(item => new DriverValue(
                    item.Name,
                    ParseScalar(item.Value),
                    item.Time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(item.Time) : DateTimeOffset.UtcNow,
                    DriverDataQuality.Good))
                .ToArray();
            if (values.Length == 0)
                return 0;
            await sink.OnDataAsync(
                new DriverPushMessage(nextMessageId("data"), context.DeviceId, values, null, null, DateTimeOffset.UtcNow),
                cancellationToken);
            return values.Length;
        }

        public async Task<int> PostEventAsync(string deviceCode, EventModel[] items, CancellationToken cancellationToken = default)
        {
            if (!await EnsureKnownDeviceAsync(deviceCode, cancellationToken))
                return 0;
            foreach (var item in items)
            {
                var occurredAt = item.Time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(item.Time) : DateTimeOffset.UtcNow;
                var payload = JsonSerializer.SerializeToElement(new
                {
                    item.Type,
                    item.Name,
                    item.Remark,
                    item.Data
                });
                await sink.OnDataAsync(
                    new DriverPushMessage(nextMessageId("event"), context.DeviceId, [], item.Name ?? item.Type ?? "device-event", payload, occurredAt),
                    cancellationToken);
            }
            return items.Length;
        }

        public void PostProperty()
        {
            var snapshot = Properties.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            PostPropertyAsync(Code, snapshot, CancellationToken.None).GetAwaiter().GetResult();
        }

        public void SetProperty(string name, object? value) => Properties[name] = value;

        public bool AddData(string name, string value)
        {
            _pendingData[name] = value;
            return true;
        }

        public bool WriteEvent(string type, string name, string remark)
        {
            PostEventAsync(Code, [new EventModel { Type = type, Name = name, Remark = remark, Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }])
                .GetAwaiter().GetResult();
            return true;
        }

        public void RegisterService(string service, Delegate method)
        {
            if (string.IsNullOrWhiteSpace(service))
                throw new ArgumentException("Service name is required.", nameof(service));
            Services[service] = method ?? throw new ArgumentNullException(nameof(method));
        }

        private async Task<bool> EnsureKnownDeviceAsync(string deviceCode, CancellationToken cancellationToken)
        {
            if (deviceCode.Equals(Code, StringComparison.Ordinal))
                return true;
            if (string.IsNullOrWhiteSpace(deviceCode))
                return false;
            await sink.OnDiscoveredAsync(
                new DiscoveredDevice(
                    deviceCode,
                    deviceCode,
                    "Device",
                    EmptyObject(),
                    EmptyObject(),
                    new Dictionary<string, string> { ["newlife.status"] = "data-received-unbound" }),
                cancellationToken);
            return false;
        }

        private static IEnumerable<KeyValuePair<string, object?>> FlattenProperties(object items)
        {
            if (items is IEnumerable<KeyValuePair<string, object?>> typed)
                return typed;
            if (items is IDictionary dictionary)
            {
                var values = new List<KeyValuePair<string, object?>>();
                foreach (DictionaryEntry entry in dictionary)
                    if (entry.Key is not null)
                        values.Add(new KeyValuePair<string, object?>(entry.Key.ToString() ?? string.Empty, entry.Value));
                return values;
            }
            return items.GetType().GetProperties()
                .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
                .Select(property => new KeyValuePair<string, object?>(property.Name, property.GetValue(items)));
        }

        private static JsonElement ParseScalar(string? value)
        {
            if (value is null)
                return ToJson(null);
            try
            {
                using var document = JsonDocument.Parse(value);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return JsonSerializer.SerializeToElement(value);
            }
        }
    }
}
