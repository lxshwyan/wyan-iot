using System.Text.Json;
using System.Text.Json.Nodes;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Diagnostics;

public sealed record DeviceDiscovery(Guid Id, Guid TenantId, Guid SourceDeviceId, Guid SourceProfileId,
    string DriverId, string ExternalId, string Name, string Kind, string TransportConfig, string DeviceConfig,
    DateTimeOffset DiscoveredAt, Guid? RegisteredDeviceId = null);

public sealed class DiscoveryCatalog(IPlatformDocumentStore documents, TimeProvider time)
{
    public const string Kind = "device-discovery";
    public async ValueTask<DeviceDiscovery> ObserveAsync(Guid tenantId, Guid sourceDeviceId, Guid profileId, string driverId,
        string externalId, string name, string kind, JsonElement transport, JsonElement configuration, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(externalId) || externalId.Length > 200) throw new DomainRuleException("discovery.identity_invalid", "发现候选缺少有效的设备标识。");
        var id = DocumentData.StableId($"discovery:{tenantId}:{sourceDeviceId}:{externalId.Trim().ToLowerInvariant()}");
        var existing = await documents.FindAsync(tenantId, Kind, id, ct);
        if (existing?.State == "Registered") return existing.Read<DeviceDiscovery>();
        var data = new DeviceDiscovery(id, tenantId, sourceDeviceId, profileId, driverId, externalId.Trim(),
            name.Length > 128 ? name[..128] : name, kind, SafeConfiguration(transport), SafeConfiguration(configuration), time.GetUtcNow());
        await documents.TrySaveAsync(new(id, tenantId, Kind, data.Name, "Pending", time.GetUtcNow().AddHours(24), DocumentData.Write(data),
            (existing?.Revision ?? 0) + 1, time.GetUtcNow(), sourceDeviceId), existing?.Revision ?? 0, ct);
        var page = await documents.QueryAsync(tenantId, Kind, new(PageSize: 1000, ParentId: sourceDeviceId, DataProjection: "None"), ct);
        foreach (var old in page.Items.Skip(200)) await documents.TryDeleteAsync(tenantId, Kind, old.Id, old.Revision, ct);
        return data;
    }
    public async ValueTask<DeviceDiscovery> RequiredAsync(Guid tenantId, Guid id, CancellationToken ct = default)
    {
        var row = await documents.FindAsync(tenantId, Kind, id, ct);
        return row?.DueAt > time.GetUtcNow() ? row.Read<DeviceDiscovery>()
            : throw new ResourceNotFoundException("discovery.not_found", "发现候选不存在或已过期，请重新发现设备。");
    }
    public async ValueTask RegisterAsync(DeviceDiscovery candidate, Guid deviceId, CancellationToken ct)
    {
        var row = await documents.FindAsync(candidate.TenantId, Kind, candidate.Id, ct) ?? throw new ResourceNotFoundException("discovery.not_found", "发现候选已过期。");
        if (row.Read<DeviceDiscovery>().RegisteredDeviceId is { } prior && prior != deviceId)
            throw new DomainRuleException("discovery.already_registered", "该候选已录入为其他设备。");
        await documents.TrySaveAsync(row with
        {
            State = "Registered",
            Data = DocumentData.Write(candidate with { RegisteredDeviceId = deviceId }),
            Revision = row.Revision + 1,
            UpdatedAt = time.GetUtcNow()
        }, row.Revision, ct);
    }
    public ValueTask<int> PurgeExpiredAsync(CancellationToken ct = default) =>
        DiagnosticDocumentRetention.PurgeAsync(documents, Kind, time.GetUtcNow(), ct);

    private static string SafeConfiguration(JsonElement value)
    {
        try
        {
            var node = JsonNode.Parse(DiagnosticSanitizer.FormatPayload(value)!);
            if (node is not JsonObject) return "{}";
            RemoveRedactions(node); return node.ToJsonString();
        }
        catch (JsonException) { return "{}"; }
    }
    private static void RemoveRedactions(JsonNode node)
    {
        if (node is JsonObject map)
            foreach (var key in map.Select(p => p.Key).ToArray())
            {
                if (map[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Contains("[REDACTED]", StringComparison.Ordinal)) map.Remove(key);
                else if (map[key] is { } child) RemoveRedactions(child);
            }
        else if (node is JsonArray array) foreach (var child in array) if (child is not null) RemoveRedactions(child);
    }
}
