using System.Runtime.CompilerServices;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace IoTPlatform.Adapters.OpcUa;

public sealed class OpcUaDriver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private OpcUaSettings? _settings;
    private ITelemetryContext? _telemetry;
    private ApplicationInstance? _application;
    private ISession? _session;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.opcua.already_started", "OPC UA driver is already started.");
        _settings = OpcUaSettings.Parse(context.TransportConfig, context.DeviceConfig);
        foreach (var point in context.Points)
        {
            OpcUaPoint.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.opcua.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }
        _context = context;
        _sink = sink;
        try
        {
            await ConnectAsync(cancellationToken);
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow), cancellationToken);
        }
        catch (Exception exception)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Faulted, exception.Message, DateTimeOffset.UtcNow), cancellationToken);
            await ResetAsync(CancellationToken.None);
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
        await ResetAsync(cancellationToken);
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
        try
        {
            await EnsureConnectedAsync(cancellationToken);
            var values = new List<DriverValue>(request.Points.Count);
            foreach (var point in request.Points)
            {
                var node = OpcUaPoint.Parse(point);
                var data = await _session!.ReadValueAsync(node.NodeId, cancellationToken);
                var quality = StatusCode.IsGood(data.StatusCode)
                    ? DriverDataQuality.Good
                    : StatusCode.IsUncertain(data.StatusCode)
                        ? DriverDataQuality.Uncertain
                        : DriverDataQuality.Bad;
                values.Add(new DriverValue(
                    point.PointId,
                    OpcUaJson.Serialize(data.WrappedValue.AsBoxedObject()),
                    data.SourceTimestamp == DateTimeUtc.MinValue
                        ? DateTimeOffset.UtcNow
                        : data.SourceTimestamp.ToDateTimeOffset(),
                    quality));
            }
            return new DriverReadResult(true, values);
        }
        catch (Exception exception) when (exception is ServiceResultException or IOException or TimeoutException or InvalidOperationException)
        {
            return new DriverReadResult(false, [], "opcua.read_failed", exception.Message);
        }
    }

    public async ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Items.Count == 0) return Success(0);
        try
        {
            await EnsureConnectedAsync(cancellationToken);
            ArrayOf<WriteValue> writes = request.Items.Select(item =>
                {
                    var node = OpcUaPoint.Parse(item.Point);
                    return new WriteValue
                    {
                        NodeId = node.NodeId,
                        AttributeId = Attributes.Value,
                        Value = new DataValue(OpcUaJson.ToVariant(OpcUaJson.Deserialize(item.Value, node.ValueType))),
                    };
                })
                .ToArray();
            var response = await _session!.WriteAsync(null, writes, cancellationToken);
            for (var index = 0; index < response.Results.Count; index++)
            {
                if (StatusCode.IsBad(response.Results[index]))
                    return Failure("opcua.write_rejected", $"Server rejected point '{request.Items[index].Point.PointId}' with {response.Results[index]}.");
            }
            return Success(request.Items.Count);
        }
        catch (Exception exception) when (exception is ServiceResultException or IOException or TimeoutException or InvalidOperationException or DriverContractException or OverflowException)
        {
            return Failure("opcua.write_failed", exception.Message);
        }
    }

    public async ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        var context = RequireStarted();
        if (!DriverFunctionMapping.TryResolve(context.DeviceConfig, request, _points, out var point, out var value, out var error))
            return Failure("opcua.command_invalid", error!);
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
        _lifecycle.Dispose();
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var settings = _settings ?? throw new DriverContractException("driver.opcua.not_started", "OPC UA driver is not configured.");
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (_session?.Connected == true) return;
            await ResetCoreAsync(CancellationToken.None);
            var telemetry = DefaultTelemetry.Create(_ => { });
            var application = new ApplicationInstance(telemetry)
            {
                ApplicationName = "IoTPlatform.DeviceGateway",
                ApplicationType = ApplicationType.Client,
            };
            var configuration = await application
                .Build($"urn:{Environment.MachineName}:iot-platform:gateway", "urn:iot-platform:device-gateway")
                .AsClient()
                .AddSecurityConfiguration(
                    new[]
                    {
                        new CertificateIdentifier
                        {
                            StoreType = CertificateStoreIdentifier.DetermineStoreType(Path.Combine(settings.PkiRoot, "own")),
                            StorePath = Path.Combine(settings.PkiRoot, "own"),
                            SubjectName = "CN=IoTPlatform.DeviceGateway",
                        },
                    },
                    settings.PkiRoot,
                    Path.Combine(settings.PkiRoot, "rejected"))
                .SetAutoAcceptUntrustedCertificates(settings.AutoAcceptUntrustedCertificates)
                .SetRejectSHA1SignedCertificates(true)
                .SetMinimumCertificateKeySize(2048)
                .CreateAsync(cancellationToken);
            await application.CheckApplicationInstanceCertificatesAsync(false, 2048, cancellationToken);
            var endpoint = await CoreClientUtils.SelectEndpointAsync(
                configuration,
                settings.EndpointUrl,
                settings.UseSecurity,
                telemetry,
                cancellationToken)
                ?? throw new ServiceResultException(StatusCodes.BadNoMatch, "No compatible OPC UA endpoint was found.");
            IUserIdentity identity = string.IsNullOrWhiteSpace(settings.Username)
                ? new UserIdentity()
                : new UserIdentity(settings.Username, System.Text.Encoding.UTF8.GetBytes(settings.Password!));
            var session = await new DefaultSessionFactory(telemetry).CreateAsync(
                configuration,
                new ConfiguredEndpoint(
                    new ConfiguredEndpointCollection(configuration),
                    endpoint,
                    EndpointConfiguration.Create(configuration)),
                false,
                "IoTPlatform.DeviceGateway",
                checked((uint)settings.SessionTimeoutMilliseconds),
                identity,
                default,
                cancellationToken);
            _telemetry = telemetry;
            _application = application;
            _session = session;
        }
        catch
        {
            await ResetCoreAsync(CancellationToken.None);
            throw;
        }
        finally { _lifecycle.Release(); }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_session?.Connected == true) return;
        await ConnectAsync(cancellationToken);
        if (_context is not null && _sink is not null)
        {
            await _sink.OnConnectionChangedAsync(
                new DriverConnectionChange(_context.DeviceId, DriverConnectionStatus.Online, "reconnected", DateTimeOffset.UtcNow), cancellationToken);
        }
    }

    private async Task ResetAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try { await ResetCoreAsync(cancellationToken); }
        finally { _lifecycle.Release(); }
    }

    private async Task ResetCoreAsync(CancellationToken cancellationToken)
    {
        if (_session is not null)
        {
            try { await _session.CloseAsync(cancellationToken); }
            catch (ServiceResultException) { }
            _session.Dispose();
        }
        if (_application is not null)
            await _application.DisposeAsync();
        (_telemetry as IDisposable)?.Dispose();
        _session = null;
        _application = null;
        _telemetry = null;
    }

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.opcua.not_started", "OPC UA driver is not started.");

    private static DriverOperationResult Success(int count) => new(
        true, "Succeeded",
        new Dictionary<string, JsonElement> { ["affectedCount"] = JsonSerializer.SerializeToElement(count) });

    private static DriverOperationResult Failure(string code, string message) => new(
        false, "Failed", new Dictionary<string, JsonElement>(), code, message);
}

internal enum OpcUaValueType { Auto, Boolean, Int16, UInt16, Int32, UInt32, Int64, UInt64, Float, Double, String }

internal sealed record OpcUaPoint(DriverPoint Point, NodeId NodeId, OpcUaValueType ValueType)
{
    public static OpcUaPoint Parse(DriverPoint point)
    {
        var separator = point.Address.LastIndexOf('|');
        var nodeText = separator > 0 ? point.Address[..separator] : point.Address;
        var typeText = separator > 0 ? point.Address[(separator + 1)..] : null;
        NodeId nodeId;
        try { nodeId = NodeId.Parse(nodeText); }
        catch (Exception exception) when (exception is ServiceResultException or FormatException)
        {
            throw new DriverContractException("opcua.node_id_invalid", $"Point '{point.PointId}' has an invalid NodeId: {exception.Message}");
        }
        var type = typeText?.ToLowerInvariant() switch
        {
            null or "" => DefaultType(point),
            "auto" => OpcUaValueType.Auto,
            "bool" or "boolean" => OpcUaValueType.Boolean,
            "int16" => OpcUaValueType.Int16,
            "uint16" => OpcUaValueType.UInt16,
            "int32" => OpcUaValueType.Int32,
            "uint32" => OpcUaValueType.UInt32,
            "int64" => OpcUaValueType.Int64,
            "uint64" => OpcUaValueType.UInt64,
            "float" or "float32" => OpcUaValueType.Float,
            "double" or "float64" => OpcUaValueType.Double,
            "string" => OpcUaValueType.String,
            _ => throw new DriverContractException("opcua.value_type_invalid", $"Point '{point.PointId}' has an unsupported OPC UA value type."),
        };
        return new OpcUaPoint(point, nodeId, type);
    }

    private static OpcUaValueType DefaultType(DriverPoint point) => point.DataType.ToLowerInvariant() switch
    {
        "boolean" => OpcUaValueType.Boolean,
        "integer" or "enumeration" => OpcUaValueType.Int32,
        "decimal" => OpcUaValueType.Double,
        "string" => OpcUaValueType.String,
        _ => OpcUaValueType.Auto,
    };
}

internal sealed record OpcUaSettings(
    string EndpointUrl,
    string PkiRoot,
    bool UseSecurity,
    bool AutoAcceptUntrustedCertificates,
    int SessionTimeoutMilliseconds,
    string? Username,
    string? Password)
{
    public static OpcUaSettings Parse(JsonElement transport, JsonElement device)
    {
        var endpoint = RequiredText(transport, "endpointUrl", "opcua.endpoint_required");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("opc.tcp" or "opc.https" or "opc.wss"))
            throw new DriverContractException("opcua.endpoint_invalid", "endpointUrl must use opc.tcp, opc.https or opc.wss.");
        var pkiRoot = RequiredText(transport, "pkiRoot", "opcua.pki_root_required");
        var username = Text(device, "username");
        var passwordEnvironment = Text(device, "passwordEnvironmentVariable");
        string? password = null;
        if (!string.IsNullOrWhiteSpace(username))
        {
            if (string.IsNullOrWhiteSpace(passwordEnvironment))
                throw new DriverContractException("opcua.password_reference_required", "Username authentication requires passwordEnvironmentVariable.");
            password = Environment.GetEnvironmentVariable(passwordEnvironment);
            if (password is null)
                throw new DriverContractException("opcua.password_unavailable", $"Environment variable '{passwordEnvironment}' is not available to DeviceGateway.");
        }
        return new OpcUaSettings(
            endpoint,
            Path.GetFullPath(pkiRoot),
            Boolean(transport, "useSecurity", true),
            Boolean(transport, "autoAcceptUntrustedCertificates", false),
            Integer(transport, "sessionTimeoutMs", 60_000, 1_000, 3_600_000),
            username,
            password);
    }

    private static string RequiredText(JsonElement source, string name, string code)
        => Text(source, name) is { Length: > 0 } value
            ? value
            : throw new DriverContractException(code, $"{name} is required.");

    private static string? Text(JsonElement source, string name)
        => source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim()
            : null;

    private static bool Boolean(JsonElement source, string name, bool fallback)
        => source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var property)
            ? property.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new DriverContractException("opcua.config_invalid", $"{name} must be boolean."),
            }
            : fallback;

    private static int Integer(JsonElement source, string name, int fallback, int min, int max)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(name, out var property)) return fallback;
        if (!property.TryGetInt32(out var value) || value < min || value > max)
            throw new DriverContractException("opcua.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }
}

internal static class OpcUaJson
{
    public static Variant ToVariant(object value) => value switch
    {
        bool typed => Variant.From(typed),
        short typed => Variant.From(typed),
        ushort typed => Variant.From(typed),
        int typed => Variant.From(typed),
        uint typed => Variant.From(typed),
        long typed => Variant.From(typed),
        ulong typed => Variant.From(typed),
        float typed => Variant.From(typed),
        double typed => Variant.From(typed),
        string typed => Variant.From(typed),
        _ => throw new DriverContractException("opcua.value_invalid", $"OPC UA value type '{value.GetType().Name}' is not supported for writing."),
    };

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
        Guid typed => JsonSerializer.SerializeToElement(typed),
        byte[] typed => JsonSerializer.SerializeToElement(Convert.ToBase64String(typed)),
        Array typed => JsonSerializer.SerializeToElement(typed.Cast<object?>().Select(item => Serialize(item)).ToArray()),
        _ => JsonSerializer.SerializeToElement(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)),
    };

    public static object Deserialize(JsonElement value, OpcUaValueType type) => type switch
    {
        OpcUaValueType.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        OpcUaValueType.Int16 when value.TryGetInt16(out var result) => result,
        OpcUaValueType.UInt16 when value.TryGetUInt16(out var result) => result,
        OpcUaValueType.Int32 when value.TryGetInt32(out var result) => result,
        OpcUaValueType.UInt32 when value.TryGetUInt32(out var result) => result,
        OpcUaValueType.Int64 when value.TryGetInt64(out var result) => result,
        OpcUaValueType.UInt64 when value.TryGetUInt64(out var result) => result,
        OpcUaValueType.Float when value.TryGetSingle(out var result) && float.IsFinite(result) => result,
        OpcUaValueType.Double when value.TryGetDouble(out var result) && double.IsFinite(result) => result,
        OpcUaValueType.String when value.ValueKind == JsonValueKind.String => value.GetString() ?? string.Empty,
        OpcUaValueType.Auto => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number when value.TryGetDouble(out var number) && double.IsFinite(number) => number,
            JsonValueKind.String => value.GetString() ?? string.Empty,
            _ => throw new DriverContractException("opcua.value_invalid", "OPC UA write value must be a scalar JSON value."),
        },
        _ => throw new DriverContractException("opcua.value_invalid", $"OPC UA value does not match {type}."),
    };
}
