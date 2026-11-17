using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.Redfish;

public sealed class RedfishDriver(DriverManifest manifest) : IPlatformDeviceDriver
{
    private const int DiagnosticFrameLimit = 65_536;
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly Dictionary<string, DriverPoint> _points = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _resources = new(StringComparer.OrdinalIgnoreCase);
    private DriverStartContext? _context;
    private IDriverDataSink? _sink;
    private RedfishSettings? _settings;
    private HttpClient? _client;

    public DriverManifest Manifest { get; } = manifest;

    public async ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken)
    {
        if (_context is not null)
            throw new DriverContractException("driver.redfish.already_started", "Redfish driver is already started.");

        _settings = RedfishSettings.Parse(context.TransportConfig, context.DeviceConfig);
        foreach (var point in context.Points)
        {
            RedfishPoint.Parse(point);
            if (!_points.TryAdd(point.PointId, point))
                throw new DriverContractException("driver.redfish.point_duplicate", $"Point '{point.PointId}' is duplicated.");
        }
        if (_points.Count == 0)
            throw new DriverContractException("driver.redfish.point_required", "At least one Redfish point is required to verify the BMC connection.");

        _context = context;
        _sink = sink;
        try
        {
            OpenClient(_settings);
            await EnsureRequiredResourcesAsync(_points.Values.Select(RedfishPoint.Parse), cancellationToken);
            var probe = await ReadCoreAsync([_points.Values.First()], cancellationToken);
            if (!probe.Succeeded)
                throw new IOException(probe.ErrorMessage ?? probe.ErrorCode ?? "Redfish service did not answer the connection probe.");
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
        var parsed = request.Points.Select(RedfishPoint.Parse).ToArray();

        await _io.WaitAsync(cancellationToken);
        try
        {
            await EnsureRequiredResourcesAsync(parsed, cancellationToken);
            return await ReadCoreAsync(request.Points, cancellationToken);
        }
        finally { _io.Release(); }
    }

    public ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        return ValueTask.FromResult(NotSupported("redfish.write_not_supported", "Redfish PATCH is disabled in the first certified adapter version."));
    }

    public ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken)
    {
        RequireStarted();
        return ValueTask.FromResult(NotSupported("redfish.command_not_supported", "Redfish Actions are disabled in the first certified adapter version."));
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

    private async Task<DriverReadResult> ReadCoreAsync(IReadOnlyList<DriverPoint> points, CancellationToken cancellationToken)
    {
        var client = _client ?? throw new DriverContractException("driver.redfish.not_started", "Redfish HTTP client is not available.");
        var parsed = points.Select(RedfishPoint.Parse).ToArray();
        var values = new List<DriverValue>(points.Count);
        byte[]? lastRequest = null;
        byte[]? lastResponse = null;
        try
        {
            foreach (var group in parsed.GroupBy(point => ResolveResourcePath(point.Resource), StringComparer.Ordinal))
            {
                lastRequest = Encoding.UTF8.GetBytes($"GET {group.Key}");
                using var response = await client.GetAsync(group.Key, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                EnsureSuccess(response, group.Key);
                var payload = await ReadBoundedAsync(response, _settings!.MaxResponseBytes, cancellationToken);
                lastResponse = payload.Length <= DiagnosticFrameLimit ? payload : payload[..DiagnosticFrameLimit];
                using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 64 });
                foreach (var point in group)
                {
                    var selected = JsonPointer.Resolve(document.RootElement, point.Pointer, point.Point.PointId);
                    values.Add(new DriverValue(
                        point.Point.PointId,
                        RedfishJson.Convert(selected, point.Point.DataType, point.Point.PointId),
                        DateTimeOffset.UtcNow,
                        DriverDataQuality.Good));
                }
            }
            return new DriverReadResult(true, values, RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (TaskCanceledException exception)
        {
            return new DriverReadResult(false, [], "redfish.timeout", SafeMessage(exception), RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (RedfishHttpException exception)
        {
            return new DriverReadResult(false, [], exception.Code, exception.Message, RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (JsonException exception)
        {
            return new DriverReadResult(false, [], "redfish.invalid_payload", SafeMessage(exception), RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            return new DriverReadResult(false, [], "redfish.request_failed", SafeMessage(exception), RequestFrame: lastRequest, ResponseFrame: lastResponse);
        }
    }

    private async Task EnsureRequiredResourcesAsync(IEnumerable<RedfishPoint> points, CancellationToken cancellationToken)
    {
        var aliases = points.Select(point => point.Resource)
            .Where(resource => resource.StartsWith('$'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var alias in aliases)
        {
            if (_resources.ContainsKey(alias)) continue;
            if (_settings!.ResourceOverrides.TryGetValue(alias[1..], out var configured))
            {
                _resources[alias] = RedfishSettings.ValidateResourcePath(configured, $"resourceOverrides.{alias[1..]}");
                continue;
            }
            var collection = alias.ToLowerInvariant() switch
            {
                "$system" => "/redfish/v1/Systems",
                "$chassis" => "/redfish/v1/Chassis",
                "$manager" => "/redfish/v1/Managers",
                _ => throw new DriverContractException("redfish.resource_alias_invalid", $"Unsupported Redfish resource alias '{alias}'."),
            };
            _resources[alias] = await DiscoverFirstMemberAsync(collection, cancellationToken);
        }
    }

    private async Task<string> DiscoverFirstMemberAsync(string collectionPath, CancellationToken cancellationToken)
    {
        var client = _client ?? throw new DriverContractException("driver.redfish.not_started", "Redfish HTTP client is not available.");
        using var response = await client.GetAsync(collectionPath, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureSuccess(response, collectionPath);
        var payload = await ReadBoundedAsync(response, _settings!.MaxResponseBytes, cancellationToken);
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 64 });
        if (!document.RootElement.TryGetProperty("Members", out var members)
            || members.ValueKind != JsonValueKind.Array
            || members.GetArrayLength() == 0
            || !members[0].TryGetProperty("@odata.id", out var id)
            || id.ValueKind != JsonValueKind.String)
            throw new RedfishHttpException("redfish.resource_not_found", $"Redfish collection '{collectionPath}' does not expose a first member.");
        return RedfishSettings.ValidateResourcePath(id.GetString() ?? string.Empty, "@odata.id");
    }

    private string ResolveResourcePath(string resource)
        => resource.StartsWith('$')
            ? _resources.TryGetValue(resource, out var path)
                ? path
                : throw new DriverContractException("redfish.resource_not_resolved", $"Redfish resource alias '{resource}' is not resolved.")
            : resource;

    private void OpenClient(RedfishSettings settings)
    {
        _client?.Dispose();
        var client = new HttpClient(new HttpClientHandler(), disposeHandler: true)
        {
            BaseAddress = settings.BaseUri,
            Timeout = TimeSpan.FromMilliseconds(settings.TimeoutMilliseconds),
        };
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.Username}:{settings.Password}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("IoTPlatform-Redfish/1.0");
        _client = client;
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int limit, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > 0 and var length && length > limit)
            throw new RedfishHttpException("redfish.response_too_large", $"Redfish response exceeds the configured {limit}-byte limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream(Math.Min(limit, 64 * 1024));
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var count = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken);
            if (count == 0) break;
            if (buffer.Length + count > limit)
                throw new RedfishHttpException("redfish.response_too_large", $"Redfish response exceeds the configured {limit}-byte limit.");
            await buffer.WriteAsync(chunk.AsMemory(0, count), cancellationToken);
        }
        return buffer.ToArray();
    }

    private static void EnsureSuccess(HttpResponseMessage response, string path)
    {
        if (response.IsSuccessStatusCode) return;
        var code = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "redfish.authentication_failed",
            HttpStatusCode.NotFound => "redfish.resource_not_found",
            _ => "redfish.http_error",
        };
        throw new RedfishHttpException(code, $"Redfish GET '{path}' returned HTTP {(int)response.StatusCode}.");
    }

    private DriverStartContext RequireStarted() => _context
        ?? throw new DriverContractException("driver.redfish.not_started", "Redfish driver is not started.");

    private void Reset()
    {
        _client?.Dispose();
        _client = null;
        _context = null;
        _sink = null;
        _settings = null;
        _points.Clear();
        _resources.Clear();
    }

    private static DriverOperationResult NotSupported(string code, string message) => new(
        false, "NotSupported", new Dictionary<string, JsonElement>(), code, message);

    private static string SafeMessage(Exception exception) => exception switch
    {
        HttpRequestException => "Redfish endpoint could not be reached or its TLS certificate was rejected.",
        TaskCanceledException => "Redfish request timed out.",
        _ => exception.Message,
    };
}

internal sealed record RedfishPoint(DriverPoint Point, string Resource, string Pointer)
{
    public static RedfishPoint Parse(DriverPoint point)
    {
        var separator = point.Address.IndexOf('#');
        if (separator <= 0)
            throw new DriverContractException("redfish.address_invalid", $"Point '{point.PointId}' must use resource#/json/pointer.");
        var resource = point.Address[..separator].Trim();
        var pointer = point.Address[(separator + 1)..];
        if (resource.StartsWith('$'))
        {
            if (resource is not ("$system" or "$chassis" or "$manager"))
                throw new DriverContractException("redfish.resource_alias_invalid", $"Point '{point.PointId}' uses an unsupported resource alias.");
        }
        else
        {
            resource = RedfishSettings.ValidateResourcePath(resource, $"point '{point.PointId}' resource");
        }
        JsonPointer.Validate(pointer, point.PointId);
        return new RedfishPoint(point, resource, pointer);
    }
}

internal sealed record RedfishSettings(
    Uri BaseUri,
    int TimeoutMilliseconds,
    int MaxResponseBytes,
    string Username,
    string Password,
    IReadOnlyDictionary<string, string> ResourceOverrides)
{
    public static RedfishSettings Parse(JsonElement transport, JsonElement device)
    {
        var baseUrl = RequiredText(transport, "baseUrl", "redfish.base_url_required");
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || !string.IsNullOrEmpty(baseUri.UserInfo)
            || !string.IsNullOrEmpty(baseUri.Fragment)
            || (baseUri.Scheme != Uri.UriSchemeHttps && !(baseUri.Scheme == Uri.UriSchemeHttp && IPAddress.IsLoopback(ResolveLiteralHost(baseUri)))))
        {
            throw new DriverContractException("redfish.base_url_invalid", "baseUrl must be HTTPS; loopback HTTP is accepted only for local protocol tests.");
        }
        var username = RequiredText(device, "username", "redfish.username_required");
        var variableName = Text(device, "passwordEnvironmentVariable") ?? "IOT_REDFISH_PASSWORD";
        if (!IsValidEnvironmentVariableName(variableName))
            throw new DriverContractException("redfish.password_reference_invalid", "passwordEnvironmentVariable must be an uppercase environment variable name.");
        var password = Environment.GetEnvironmentVariable(variableName)
            ?? throw new DriverContractException("redfish.password_unavailable", $"Environment variable '{variableName}' is not available to DeviceGateway.");
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (device.ValueKind == JsonValueKind.Object && device.TryGetProperty("resourceOverrides", out var configured))
        {
            if (configured.ValueKind != JsonValueKind.Object)
                throw new DriverContractException("redfish.resource_overrides_invalid", "resourceOverrides must be an object.");
            foreach (var property in configured.EnumerateObject())
            {
                if (property.Name is not ("system" or "chassis" or "manager") || property.Value.ValueKind != JsonValueKind.String)
                    throw new DriverContractException("redfish.resource_overrides_invalid", "resourceOverrides accepts only string system, chassis and manager paths.");
                overrides[property.Name] = ValidateResourcePath(property.Value.GetString() ?? string.Empty, $"resourceOverrides.{property.Name}");
            }
        }
        return new RedfishSettings(
            baseUri,
            Integer(transport, "timeoutMs", 5_000, 500, 60_000),
            Integer(transport, "maxResponseBytes", 1_048_576, 1_024, 8_388_608),
            username,
            password,
            overrides);
    }

    public static string ValidateResourcePath(string value, string source)
    {
        if (!value.StartsWith("/redfish/v1/", StringComparison.Ordinal)
            || value.Contains("..", StringComparison.Ordinal)
            || value.Contains('?', StringComparison.Ordinal)
            || value.Contains('#', StringComparison.Ordinal))
            throw new DriverContractException("redfish.resource_path_invalid", $"{source} must be an absolute /redfish/v1/... resource path without query or fragment.");
        return value;
    }

    private static IPAddress ResolveLiteralHost(Uri uri)
    {
        if (uri.IsLoopback) return IPAddress.Loopback;
        return IPAddress.TryParse(uri.Host, out var address) ? address : IPAddress.None;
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
            throw new DriverContractException("redfish.config_invalid", $"{name} must be between {min} and {max}.");
        return value;
    }
}

internal static class JsonPointer
{
    public static void Validate(string pointer, string pointId)
    {
        if (pointer.Length == 0) return;
        if (!pointer.StartsWith('/'))
            throw new DriverContractException("redfish.pointer_invalid", $"Point '{pointId}' JSON Pointer must be empty or start with '/'.");
        foreach (var segment in pointer.Split('/').Skip(1))
        {
            for (var index = 0; index < segment.Length; index++)
            {
                if (segment[index] == '~' && (index + 1 >= segment.Length || segment[index + 1] is not ('0' or '1')))
                    throw new DriverContractException("redfish.pointer_invalid", $"Point '{pointId}' JSON Pointer has an invalid escape sequence.");
                if (segment[index] == '~') index++;
            }
        }
    }

    public static JsonElement Resolve(JsonElement root, string pointer, string pointId)
    {
        Validate(pointer, pointId);
        var current = root;
        if (pointer.Length == 0) return current;
        foreach (var encoded in pointer.Split('/').Skip(1))
        {
            var segment = encoded.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty(segment, out var property))
            {
                current = property;
                continue;
            }
            if (current.ValueKind == JsonValueKind.Array
                && int.TryParse(segment, out var index)
                && index >= 0
                && index < current.GetArrayLength())
            {
                current = current[index];
                continue;
            }
            throw new RedfishHttpException("redfish.pointer_not_found", $"Point '{pointId}' JSON Pointer '{pointer}' was not found.");
        }
        return current;
    }
}

internal static class RedfishJson
{
    public static JsonElement Convert(JsonElement value, string dataType, string pointId) => dataType.ToLowerInvariant() switch
    {
        "boolean" when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.Clone(),
        "integer" or "enumeration" when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var integer)
            => JsonSerializer.SerializeToElement(integer),
        "decimal" when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            => JsonSerializer.SerializeToElement(number),
        "string" when value.ValueKind == JsonValueKind.String => value.Clone(),
        "object" when value.ValueKind is JsonValueKind.Object or JsonValueKind.Array => value.Clone(),
        _ => throw new RedfishHttpException("redfish.value_type_mismatch", $"Point '{pointId}' value does not match profile data type '{dataType}'."),
    };
}

internal sealed class RedfishHttpException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}
