using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
using SnmpTimeoutException = Lextm.SharpSnmpLib.Messaging.TimeoutException;

namespace IoTPlatform.Adapters.Snmp;

public sealed class SnmpDriver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private SnmpSettings? _settings;
    private IPEndPoint? _endpoint;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.snmp.already_started", "SNMP driver is already started.");

        _settings = SnmpSettings.Parse(context.TransportConfig, context.DeviceConfig);
        foreach (var point in context.Points)
        {
            SnmpPoint.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.snmp.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }
        if (_points.Count == 0)
            throw new DriverContractException("driver.snmp.point_required", "At least one SNMP point is required to verify the agent connection.");

        _context = context;
        _sink = sink;
        try
        {
            _endpoint = await ResolveEndpointAsync(_settings, cancellationToken);
            var probe = await ReadCoreAsync([_points.Values.First()], cancellationToken);
            if (!probe.Succeeded)
                throw new IOException(probe.ErrorMessage ?? probe.ErrorCode ?? "SNMP agent did not answer the connection probe.");
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Online, null, DateTimeOffset.UtcNow),
                cancellationToken);
        }
        catch (Exception exception)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Faulted, SafeMessage(exception), DateTimeOffset.UtcNow),
                cancellationToken);
            Reset();
            throw;
        }
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        var context = _context;
        var sink = _sink;
        Reset();
        if (context is not null && sink is not null)
        {
            await sink.OnConnectionChangedAsync(
                new DriverConnectionChange(context.DeviceId, DriverConnectionStatus.Offline, "stopped", DateTimeOffset.UtcNow),
                cancellationToken);
        }
    }

    public async ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        if (request.Points.Count == 0) return new DriverReadResult(true, []);
        foreach (var point in request.Points) SnmpPoint.Parse(point);

        await _io.WaitAsync(cancellationToken);
        try
        {
            if (_endpoint is null) _endpoint = await ResolveEndpointAsync(_settings!, cancellationToken);
            return await ReadCoreAsync(request.Points, cancellationToken);
        }
        finally { _io.Release(); }
    }

    public ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        return ValueTask.FromResult(NotSupported("snmp.write_not_supported", "SNMP SET is disabled in the first certified adapter version."));
    }

    public ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        return ValueTask.FromResult(NotSupported("snmp.command_not_supported", "SNMP command mappings are not supported by this read-only adapter."));
    }

    public async IAsyncEnumerable<DiscoveredDevice> DiscoverAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        RequireStarted();
        await Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        yield break;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _io.Dispose();
    }

    private async Task<DriverReadResult> ReadCoreAsync(IReadOnlyList<DriverPoint> requestedPoints, CancellationToken cancellationToken)
    {
        var settings = _settings ?? throw new DriverContractException("driver.snmp.not_started", "SNMP driver is not configured.");
        var endpoint = _endpoint ?? throw new DriverContractException("driver.snmp.not_started", "SNMP endpoint is not resolved.");
        var values = new List<DriverValue>(requestedPoints.Count);
        byte[]? lastRequest = null;
        byte[]? lastResponse = null;

        try
        {
            foreach (var chunk in requestedPoints.Chunk(settings.MaxOidsPerRequest))
            {
                var exchange = await ExchangeAsync(endpoint, chunk, settings, cancellationToken);
                lastRequest = exchange.Request;
                lastResponse = exchange.Response;
                if (exchange.Variables.Count != chunk.Length)
                    throw new SnmpProtocolException($"SNMP agent returned {exchange.Variables.Count} values for {chunk.Length} requested OIDs.");
                for (var index = 0; index < chunk.Length; index++)
                {
                    var expected = SnmpPoint.Parse(chunk[index]);
                    var actual = exchange.Variables[index];
                    if (!actual.Id.Equals(expected.Oid))
                        throw new SnmpProtocolException($"SNMP agent returned OID '{actual.Id}' for point '{expected.Point.PointId}'.");
                    values.Add(new DriverValue(
                        expected.Point.PointId,
                        SnmpJson.Serialize(actual.Data),
                        DateTimeOffset.UtcNow,
                        DriverDataQuality.Good));
                }
            }
            return new DriverReadResult(true, values, RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is SnmpTimeoutException or System.TimeoutException or SocketException)
        {
            return new DriverReadResult(false, [], "snmp.timeout", SafeMessage(exception), RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (Exception exception) when (exception is DecryptionException)
        {
            return new DriverReadResult(false, [], "snmp.authentication_failed", "SNMP v3 authentication or privacy verification failed.", RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (Exception exception) when (exception is SnmpException or IOException or InvalidOperationException)
        {
            return new DriverReadResult(false, [], "snmp.read_failed", SafeMessage(exception), RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
    }

    private static async Task<SnmpExchange> ExchangeAsync(
        IPEndPoint endpoint,
        IReadOnlyList<DriverPoint> points,
        SnmpSettings settings,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt <= settings.Retries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(settings.TimeoutMilliseconds);
            try
            {
                return settings.Version == SnmpSecurityVersion.V2C
                    ? await ExchangeV2Async(endpoint, points, settings, timeout.Token)
                    : await ExchangeV3Async(endpoint, points, settings, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new System.TimeoutException($"SNMP request timed out after {settings.TimeoutMilliseconds} ms.");
            }
            catch (Exception exception) when (exception is SnmpTimeoutException or SocketException)
            {
                lastError = exception;
            }
        }
        throw lastError ?? new System.TimeoutException("SNMP request timed out.");
    }

    private static async Task<SnmpExchange> ExchangeV2Async(
        IPEndPoint endpoint,
        IReadOnlyList<DriverPoint> points,
        SnmpSettings settings,
        CancellationToken cancellationToken)
    {
        var variables = points.Select(point => new Variable(SnmpPoint.Parse(point).Oid)).ToList();
        var request = new GetRequestMessage(
            NextMessageId(), VersionCode.V2, new OctetString(settings.Community!), variables);
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        var response = await request.GetResponseAsync(endpoint, socket, cancellationToken);
        ValidateResponse(response);
        return new SnmpExchange(
            RedactedFrame("v2c", "GET", variables.Select(item => item.Id), null),
            RedactedFrame("v2c", "RESPONSE", response.Variables().Select(item => item.Id), response.Pdu().ErrorStatus.ToString()),
            response.Variables());
    }

    private static async Task<SnmpExchange> ExchangeV3Async(
        IPEndPoint endpoint,
        IReadOnlyList<DriverPoint> points,
        SnmpSettings settings,
        CancellationToken cancellationToken)
    {
        var discovery = Messenger.GetNextDiscovery(SnmpType.GetRequestPdu);
        var report = await discovery.GetResponseAsync(endpoint, cancellationToken);
        IAuthenticationProvider authentication;
        if (settings.AuthenticationProtocol == "sha1")
        {
#pragma warning disable CS0618 // Explicit legacy compatibility choice; SHA-256 remains the default.
            authentication = new SHA1AuthenticationProvider(new OctetString(settings.AuthenticationPassword!));
#pragma warning restore CS0618
        }
        else
        {
            authentication = new SHA256AuthenticationProvider(new OctetString(settings.AuthenticationPassword!));
        }
        IPrivacyProvider privacy = settings.Version == SnmpSecurityVersion.V3AuthNoPriv
            ? new DefaultPrivacyProvider(authentication)
            : settings.PrivacyProtocol == "aes256"
                ? new AES256PrivacyProvider(new OctetString(settings.PrivacyPassword!), authentication)
                : new AESPrivacyProvider(new OctetString(settings.PrivacyPassword!), authentication);
        var variables = points.Select(point => new Variable(SnmpPoint.Parse(point).Oid)).ToList();
        var request = new GetRequestMessage(
            VersionCode.V3,
            NextMessageId(),
            NextMessageId(),
            new OctetString(settings.Username!),
            new OctetString(string.Empty),
            variables,
            privacy,
            Messenger.MaxMessageSize,
            report);
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        var response = await request.GetResponseAsync(endpoint, socket, cancellationToken);
        ValidateResponse(response);
        return new SnmpExchange(
            RedactedFrame("v3", "GET", variables.Select(item => item.Id), null),
            RedactedFrame("v3", "RESPONSE", response.Variables().Select(item => item.Id), response.Pdu().ErrorStatus.ToString()),
            response.Variables());
    }

    private static void ValidateResponse(ISnmpMessage response)
    {
        if (response.Pdu().ErrorStatus.ToInt32() == (int)ErrorCode.NoError) return;
        throw new SnmpProtocolException($"SNMP agent returned {response.Pdu().ErrorStatus} at index {response.Pdu().ErrorIndex}.");
    }

    private static async Task<IPEndPoint> ResolveEndpointAsync(SnmpSettings settings, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(settings.Host, out var address)) return new IPEndPoint(address, settings.Port);
        var addresses = await Dns.GetHostAddressesAsync(settings.Host, cancellationToken);
        address = addresses.FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetworkV6)
            ?? throw new DriverContractException("snmp.host_unresolved", $"SNMP host '{settings.Host}' did not resolve to an IP address.");
        return new IPEndPoint(address, settings.Port);
    }

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.snmp.not_started", "SNMP driver is not started.");

    private void Reset()
    {
        _context = null;
        _sink = null;
        _settings = null;
        _endpoint = null;
        _points.Clear();
    }

    private static int NextMessageId() => Random.Shared.Next(1, int.MaxValue);

    private static byte[] RedactedFrame(string version, string operation, IEnumerable<ObjectIdentifier> oids, string? status)
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            protocol = "SNMP",
            version,
            operation,
            oids = oids.Select(oid => oid.ToString()).ToArray(),
            status,
            credentials = "[REDACTED]",
        }));

    private static DriverOperationResult NotSupported(string code, string message) => new(
        false, "NotSupported", new Dictionary<string, JsonElement>(), code, message);

    private static string SafeMessage(Exception exception) => exception switch
    {
        DecryptionException => "SNMP v3 authentication or privacy verification failed.",
        _ => exception.Message,
    };

    private sealed record SnmpExchange(byte[] Request, byte[] Response, IList<Variable> Variables);
}

internal sealed record SnmpPoint(DriverPoint Point, ObjectIdentifier Oid)
{
    public static SnmpPoint Parse(DriverPoint point)
    {
        try
        {
            var address = point.Address.Trim();
            if (address.Length == 0 || address.Any(character => character is not ('.' or >= '0' and <= '9')))
                throw new FormatException("Only a numeric OID is accepted.");
            var oid = new ObjectIdentifier(address);
            return new SnmpPoint(point, oid);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            throw new DriverContractException("snmp.oid_invalid", $"Point '{point.PointId}' must use a numeric OID: {exception.Message}");
        }
    }
}

internal enum SnmpSecurityVersion { V2C, V3AuthNoPriv, V3AuthPriv }

internal sealed record SnmpSettings(
    string Host,
    int Port,
    int TimeoutMilliseconds,
    int Retries,
    int MaxOidsPerRequest,
    SnmpSecurityVersion Version,
    string? Community,
    string? Username,
    string AuthenticationProtocol,
    string? AuthenticationPassword,
    string PrivacyProtocol,
    string? PrivacyPassword)
{
    public static SnmpSettings Parse(JsonElement transport, JsonElement device)
    {
        var host = RequiredText(transport, "host", "snmp.host_required");
        if (host.Length > 253) throw new DriverContractException("snmp.host_invalid", "SNMP host cannot exceed 253 characters.");
        var versionText = Text(device, "version") ?? "v3-auth-priv";
        var version = versionText switch
        {
            "v2c" => SnmpSecurityVersion.V2C,
            "v3-auth-no-priv" => SnmpSecurityVersion.V3AuthNoPriv,
            "v3-auth-priv" => SnmpSecurityVersion.V3AuthPriv,
            _ => throw new DriverContractException("snmp.version_invalid", "version must be v2c, v3-auth-no-priv or v3-auth-priv."),
        };

        string? community = null;
        string? username = null;
        string? authenticationPassword = null;
        string? privacyPassword = null;
        if (version == SnmpSecurityVersion.V2C)
        {
            community = ResolveSecret(device, "communityEnvironmentVariable", "IOT_SNMP_COMMUNITY", "snmp.community_unavailable");
        }
        else
        {
            username = RequiredText(device, "username", "snmp.username_required");
            authenticationPassword = ResolveSecret(device, "authenticationPasswordEnvironmentVariable", "IOT_SNMP_AUTH_PASSWORD", "snmp.authentication_password_unavailable");
            if (version == SnmpSecurityVersion.V3AuthPriv)
                privacyPassword = ResolveSecret(device, "privacyPasswordEnvironmentVariable", "IOT_SNMP_PRIV_PASSWORD", "snmp.privacy_password_unavailable");
        }

        var authenticationProtocol = Text(device, "authenticationProtocol") ?? "sha256";
        if (authenticationProtocol is not ("sha256" or "sha1"))
            throw new DriverContractException("snmp.authentication_protocol_invalid", "authenticationProtocol must be sha256 or sha1.");
        var privacyProtocol = Text(device, "privacyProtocol") ?? "aes128";
        if (privacyProtocol is not ("aes128" or "aes256"))
            throw new DriverContractException("snmp.privacy_protocol_invalid", "privacyProtocol must be aes128 or aes256.");

        return new SnmpSettings(
            host,
            Integer(transport, "port", 161, 1, 65_535),
            Integer(transport, "timeoutMs", 2_000, 100, 60_000),
            Integer(transport, "retries", 1, 0, 5),
            Integer(transport, "maxOidsPerRequest", 20, 1, 100),
            version,
            community,
            username,
            authenticationProtocol,
            authenticationPassword,
            privacyProtocol,
            privacyPassword);
    }

    private static string ResolveSecret(JsonElement source, string propertyName, string fallbackName, string errorCode)
    {
        var variableName = Text(source, propertyName) ?? fallbackName;
        if (!IsValidEnvironmentVariableName(variableName))
            throw new DriverContractException("snmp.secret_reference_invalid", $"{propertyName} must be an uppercase environment variable name.");
        return Environment.GetEnvironmentVariable(variableName)
            ?? throw new DriverContractException(errorCode, $"Environment variable '{variableName}' is not available to DeviceGateway.");
    }

    private static bool IsValidEnvironmentVariableName(string value)
        => value.Length is >= 2 and <= 128
           && value[0] is >= 'A' and <= 'Z'
           && value.All(character => character is '_' or >= 'A' and <= 'Z' or >= '0' and <= '9');

    private static string RequiredText(JsonElement source, string name, string code)
        => Text(source, name) is { Length: > 0 } value
            ? value
            : throw new DriverContractException(code, $"{name} is required.");

    private static string? Text(JsonElement source, string name)
        => source.ValueKind == JsonValueKind.Object
           && source.TryGetProperty(name, out var property)
           && property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim()
            : null;

    private static int Integer(JsonElement source, string name, int fallback, int min, int max)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(name, out var property)) return fallback;
        if (!property.TryGetInt32(out var value) || value < min || value > max)
            throw new DriverContractException("snmp.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }
}

internal static class SnmpJson
{
    public static JsonElement Serialize(ISnmpData value) => value switch
    {
        Integer32 typed => JsonSerializer.SerializeToElement(typed.ToInt32()),
        Gauge32 typed => JsonSerializer.SerializeToElement(typed.ToUInt32()),
        Counter32 typed => JsonSerializer.SerializeToElement(typed.ToUInt32()),
        Counter64 typed => JsonSerializer.SerializeToElement(typed.ToUInt64()),
        TimeTicks typed => JsonSerializer.SerializeToElement(typed.ToUInt32()),
        OctetString typed when IsUtf8(typed.GetRaw()) => JsonSerializer.SerializeToElement(typed.ToString(Encoding.UTF8)),
        OctetString typed => JsonSerializer.SerializeToElement(Convert.ToBase64String(typed.GetRaw())),
        IP typed => JsonSerializer.SerializeToElement(typed.ToString()),
        ObjectIdentifier typed => JsonSerializer.SerializeToElement(typed.ToString()),
        Null => JsonSerializer.SerializeToElement<object?>(null),
        _ when value.TypeCode is SnmpType.NoSuchInstance or SnmpType.NoSuchObject or SnmpType.EndOfMibView
            => throw new SnmpProtocolException($"SNMP agent returned {value.TypeCode}."),
        _ => JsonSerializer.SerializeToElement(value.ToString()),
    };

    private static bool IsUtf8(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return !bytes.Any(value => value < 0x20 && value is not (0x09 or 0x0a or 0x0d));
        }
        catch (DecoderFallbackException) { return false; }
    }
}

internal sealed class SnmpProtocolException(string message) : IOException(message);
