using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace IoTPlatform.Tools.ModbusSimulator;

public sealed record PlatformFleetProvisioningOptions(
    Uri ApiUrl,
    Guid? TenantId,
    string DeviceHost,
    int DevicePort = 1502,
    int DeviceCount = 100,
    byte FirstUnitId = 1,
    string ProductName = "Modbus TCP 通用环境控制器",
    string GroupName = "Modbus TCP 设备",
    TimeSpan? ActivationTimeout = null)
{
    public TimeSpan EffectiveActivationTimeout => ActivationTimeout ?? TimeSpan.FromSeconds(90);
}

public sealed record PlatformFleetProvisioningResult(
    Guid TenantId,
    Guid ProductProfileId,
    int DeviceCount,
    int CreatedDevices,
    int ActiveDevices,
    int GroupCount);

public sealed class PlatformFleetProvisioner(HttpClient httpClient)
{
    private readonly HttpClient _httpClient = httpClient;

    public async Task<PlatformFleetProvisioningResult> ProvisionAsync(
        PlatformFleetProvisioningOptions options,
        CancellationToken cancellationToken = default)
    {
        Validate(options);
        _httpClient.BaseAddress = EnsureTrailingSlash(options.ApiUrl);

        var tenantId = options.TenantId ?? await ResolveTenantAsync(cancellationToken);
        var profile = await EnsurePublishedProductAsync(tenantId, options.ProductName, cancellationToken);
        var existingDevices = await ListDevicesAsync(tenantId, cancellationToken);
        var expectedExternalIds = Enumerable.Range(options.FirstUnitId, options.DeviceCount)
            .Select(unitId => $"modbus-env-{unitId:D3}")
            .ToHashSet(StringComparer.Ordinal);
        var existingByExternalId = existingDevices
            .Where(item => expectedExternalIds.Contains(item.ExternalId))
            .ToDictionary(item => item.ExternalId, StringComparer.Ordinal);

        var missing = Enumerable.Range(options.FirstUnitId, options.DeviceCount)
            .Where(unitId => !existingByExternalId.ContainsKey($"modbus-env-{unitId:D3}"))
            .ToArray();
        if (missing.Length > 0)
            await ImportDevicesAsync(options, tenantId, profile.Id, missing, cancellationToken);

        var devices = (await ListDevicesAsync(tenantId, cancellationToken))
            .Where(item => expectedExternalIds.Contains(item.ExternalId))
            .OrderBy(item => item.ExternalId, StringComparer.Ordinal)
            .ToArray();
        if (devices.Length != options.DeviceCount)
            throw new InvalidOperationException($"Expected {options.DeviceCount} devices after import but found {devices.Length}.");

        var active = await ActivateDevicesAsync(tenantId, devices, options.EffectiveActivationTimeout, cancellationToken);
        var groupCount = await EnsureGroupsAsync(tenantId, options.GroupName, devices, cancellationToken);
        return new PlatformFleetProvisioningResult(
            tenantId,
            profile.Id,
            devices.Length,
            missing.Length,
            active,
            groupCount);
    }

    private async Task<Guid> ResolveTenantAsync(CancellationToken cancellationToken)
    {
        var tenants = await GetArrayAsync("api/v1/tenants/", cancellationToken);
        if (tenants.Count == 0)
        {
            var created = await SendAsync(HttpMethod.Post, "api/v1/tenants/", new
            {
                name = "Modbus 设备联调空间",
                ownerSubjectId = (string?)null,
            }, cancellationToken);
            return created.GetProperty("id").GetGuid();
        }

        if (tenants.Count > 1)
            throw new InvalidOperationException("The platform has multiple tenants. Pass --tenant-id explicitly.");
        return tenants[0].GetProperty("id").GetGuid();
    }

    private async Task<ApiProfile> EnsurePublishedProductAsync(
        Guid tenantId,
        string productName,
        CancellationToken cancellationToken)
    {
        var page = await GetAsync($"api/v1/products/?tenantId={tenantId:D}&limit=200", cancellationToken);
        var products = page.GetProperty("items").EnumerateArray()
            .Select(ParseProfile)
            .Where(item => string.Equals(item.Model, "MODBUS-ENV-100", StringComparison.Ordinal)
                && string.Equals(item.DriverId, "core.modbus-tcp", StringComparison.Ordinal))
            .OrderByDescending(item => item.Version)
            .ToArray();

        var profile = products.FirstOrDefault(item => item.Status == "Published")
            ?? products.FirstOrDefault();
        if (profile is null)
        {
            var created = await SendAsync(
                HttpMethod.Post,
                "api/v1/products/templates/modbus-tcp-environment-controller",
                new
                {
                    tenantId,
                    name = productName,
                    manufacturer = "IoT Platform",
                    model = "MODBUS-ENV-100",
                },
                cancellationToken);
            profile = ParseProfile(created);
        }

        if (profile.Status != "Published")
        {
            var published = await SendAsync(
                HttpMethod.Post,
                $"api/v1/products/{profile.Id:D}/publish?tenantId={tenantId:D}",
                new { expectedRevision = profile.Revision, allowBreakingChanges = false },
                cancellationToken);
            profile = ParseProfile(published);
        }
        return profile;
    }

    private async Task ImportDevicesAsync(
        PlatformFleetProvisioningOptions options,
        Guid tenantId,
        Guid profileId,
        IReadOnlyList<int> unitIds,
        CancellationToken cancellationToken)
    {
        var transportConfig = JsonSerializer.Serialize(new
        {
            host = options.DeviceHost,
            port = options.DevicePort,
            connectTimeoutMs = 5_000,
            requestTimeoutMs = 3_000,
        });
        var devices = unitIds.Select(unitId => new
        {
            productProfileId = profileId,
            parentDeviceId = (Guid?)null,
            name = $"环境控制器 {unitId:D3}",
            externalId = $"modbus-env-{unitId:D3}",
            kind = "Device",
            transportConfig,
            deviceConfig = JsonSerializer.Serialize(new
            {
                unitId,
                byteOrder = "BigEndian",
                wordOrder = "BigEndian",
                functionMappings = new Dictionary<string, object>
                {
                    ["equipment.run.set"] = new { pointId = "equipment.running", valueParameter = "value" },
                    ["control.temperature_setpoint.set"] = new { pointId = "control.temperature_setpoint", valueParameter = "value" },
                },
            }),
            connectionMode = "DriverManaged",
        }).ToArray();
        var result = await SendAsync(
            HttpMethod.Post,
            "api/v1/fleet/import",
            new { tenantId, devices },
            cancellationToken);
        if (result.GetProperty("failed").GetInt32() != 0)
            throw new InvalidOperationException($"Device import returned failures: {result.GetProperty("results").GetRawText()}");
    }

    private async Task<int> ActivateDevicesAsync(
        Guid tenantId,
        IReadOnlyList<ApiDevice> devices,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var pending = devices
            .Where(item => item.LifecycleStatus is "Provisioning" or "Disabled")
            .ToDictionary(item => item.Id);
        var deadline = DateTimeOffset.UtcNow + timeout;
        string? lastError = null;
        while (pending.Count > 0 && DateTimeOffset.UtcNow < deadline)
        {
            var snapshot = pending.Values.ToArray();
            await Parallel.ForEachAsync(
                snapshot,
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 12 },
                async (device, token) =>
                {
                    try
                    {
                        await SendAsync(
                            HttpMethod.Post,
                            $"api/v1/devices/{device.Id:D}/activate?tenantId={tenantId:D}",
                            new { expectedRevision = device.Revision },
                            token);
                        lock (pending)
                            pending.Remove(device.Id);
                    }
                    catch (PlatformApiException exception) when (exception.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
                    {
                        lock (pending)
                            lastError = exception.Message;
                    }
                });
            if (pending.Count > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                var latest = (await ListDevicesAsync(tenantId, cancellationToken)).ToDictionary(item => item.Id);
                lock (pending)
                {
                    foreach (var id in pending.Keys.ToArray())
                    {
                        if (latest.TryGetValue(id, out var current))
                            pending[id] = current;
                    }
                }
            }
        }

        if (pending.Count > 0)
            throw new InvalidOperationException($"{pending.Count} devices could not be activated before timeout. Last error: {lastError ?? "unknown"}");
        return devices.Count;
    }

    private async Task<int> EnsureGroupsAsync(
        Guid tenantId,
        string rootName,
        IReadOnlyList<ApiDevice> devices,
        CancellationToken cancellationToken)
    {
        var groups = (await GetArrayAsync($"api/v1/fleet/groups?tenantId={tenantId:D}", cancellationToken))
            .Select(ParseGroup)
            .ToList();
        var root = groups.FirstOrDefault(item => item.ParentGroupId is null && item.Name == rootName);
        if (root is null)
        {
            root = ParseGroup(await SendAsync(
                HttpMethod.Post,
                "api/v1/fleet/groups",
                new { tenantId, parentGroupId = (Guid?)null, name = rootName, description = "Modbus TCP 设备接入与批量控制范围" },
                cancellationToken));
            groups.Add(root);
        }

        var groupCount = (int)Math.Ceiling(devices.Count / 10d);
        for (var index = 0; index < groupCount; index++)
        {
            var name = $"{rootName} / {index + 1:D2}";
            var groupDevices = devices.Skip(index * 10).Take(10).ToArray();
            var group = groups.FirstOrDefault(item => item.ParentGroupId == root.Id && item.Name == name);
            if (group is null)
            {
                group = ParseGroup(await SendAsync(
                    HttpMethod.Post,
                    "api/v1/fleet/groups",
                    new
                    {
                        tenantId,
                        parentGroupId = root.Id,
                        name,
                        description = $"{groupDevices[0].ExternalId}–{groupDevices[^1].ExternalId}",
                    },
                    cancellationToken));
                groups.Add(group);
            }

            var members = groupDevices.Select(item => item.Id).ToArray();
            var updated = await SendAsync(
                HttpMethod.Put,
                $"api/v1/fleet/groups/{group.Id:D}/members?tenantId={tenantId:D}",
                new { expectedRevision = group.Revision, deviceIds = members },
                cancellationToken);
            groups[groups.FindIndex(item => item.Id == group.Id)] = ParseGroup(updated);
        }
        return groupCount + 1;
    }

    private async Task<IReadOnlyList<ApiDevice>> ListDevicesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var page = await GetAsync($"api/v1/devices/?tenantId={tenantId:D}&limit=500", cancellationToken);
        return page.GetProperty("items").EnumerateArray().Select(ParseDevice).ToArray();
    }

    private async Task<IReadOnlyList<JsonElement>> GetArrayAsync(string path, CancellationToken cancellationToken) =>
        (await GetAsync(path, cancellationToken)).EnumerateArray().Select(item => item.Clone()).ToArray();

    private async Task<JsonElement> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendAsync(request, cancellationToken);
    }

    private Task<JsonElement> SendAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        return SendAsync(request, cancellationToken);
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        using (var response = await _httpClient.SendAsync(request, cancellationToken))
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var errorCode = TryReadProperty(content, "errorCode");
                var detail = TryReadProperty(content, "detail") ?? TryReadProperty(content, "title") ?? content;
                throw new PlatformApiException(response.StatusCode, errorCode, detail);
            }
            if (string.IsNullOrWhiteSpace(content))
                return JsonSerializer.SerializeToElement(new { });
            using var document = JsonDocument.Parse(content);
            return document.RootElement.Clone();
        }
    }

    private static string? TryReadProperty(string content, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ApiProfile ParseProfile(JsonElement value) => new(
        value.GetProperty("id").GetGuid(),
        value.GetProperty("model").GetString() ?? string.Empty,
        value.GetProperty("version").GetInt32(),
        value.GetProperty("status").GetString() ?? string.Empty,
        value.GetProperty("driverId").GetString() ?? string.Empty,
        value.GetProperty("revision").GetInt64());

    private static ApiDevice ParseDevice(JsonElement value) => new(
        value.GetProperty("id").GetGuid(),
        value.GetProperty("externalId").GetString() ?? string.Empty,
        value.GetProperty("lifecycleStatus").GetString() ?? string.Empty,
        value.GetProperty("revision").GetInt64());

    private static ApiGroup ParseGroup(JsonElement value) => new(
        value.GetProperty("id").GetGuid(),
        value.TryGetProperty("parentGroupId", out var parent) && parent.ValueKind != JsonValueKind.Null ? parent.GetGuid() : null,
        value.GetProperty("name").GetString() ?? string.Empty,
        value.GetProperty("revision").GetInt64());

    private static Uri EnsureTrailingSlash(Uri value) =>
        value.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? value : new Uri(value.AbsoluteUri + "/", UriKind.Absolute);

    private static void Validate(PlatformFleetProvisioningOptions options)
    {
        if (!options.ApiUrl.IsAbsoluteUri || options.ApiUrl.Scheme is not ("http" or "https"))
            throw new ArgumentException("API URL must be an absolute HTTP(S) URL.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.DeviceHost))
            throw new ArgumentException("Device host is required.", nameof(options));
        if (options.DevicePort is < 1 or > 65_535)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (options.DeviceCount is < 1 or > 247
            || options.FirstUnitId is 0 or > 247
            || options.FirstUnitId + options.DeviceCount - 1 > 247)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The provisioning Unit ID range must stay within 1..247.");
        }
    }

    private sealed record ApiProfile(Guid Id, string Model, int Version, string Status, string DriverId, long Revision);
    private sealed record ApiDevice(Guid Id, string ExternalId, string LifecycleStatus, long Revision);
    private sealed record ApiGroup(Guid Id, Guid? ParentGroupId, string Name, long Revision);
}

public sealed class PlatformApiException(HttpStatusCode statusCode, string? errorCode, string message)
    : Exception(string.IsNullOrWhiteSpace(errorCode) ? message : $"{errorCode}: {message}")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string? ErrorCode { get; } = errorCode;
}
