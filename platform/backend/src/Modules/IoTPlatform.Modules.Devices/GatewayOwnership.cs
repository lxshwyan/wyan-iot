using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Devices;

public sealed record GatewayExecutionIdentity(string GatewayId, string SessionId, TimeSpan OfflineLease);
public sealed record DeviceGatewayAssignment(string GatewayId, string? HolderGateway = null, string? HolderSession = null,
    long Fence = 0, DateTimeOffset? LeaseUntil = null, long AssignmentRevision = 1);
public sealed record GatewayExecutionLease(Guid TenantId, Guid DeviceId, string GatewayId, string SessionId, long Fence,
    DateTimeOffset ServerExpiresAt, DateTimeOffset LocalExpiresAt);

public sealed class GatewayOwnershipService(IPlatformDocumentStore documents, TimeProvider clock, IExecutionLeaseClock? leaseClock = null)
{
    public const string AssignmentKind = "device-gateway-assignment";
    public const string AuthorizationKind = "gateway-tenant-authorization";
    private ValueTask<DateTimeOffset> NowAsync(CancellationToken ct) => leaseClock?.UtcNowAsync(ct) ?? ValueTask.FromResult(clock.GetUtcNow());
    public async ValueTask<bool> IsAuthorizedAsync(Guid tenant, string gateway, CancellationToken ct = default) =>
        (await documents.FindAsync(tenant, AuthorizationKind, DocumentData.StableId(gateway), ct))?.State == "Enabled";
    public async ValueTask SetAuthorizationAsync(Guid tenant, string gateway, bool enabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gateway) || gateway.Length > 128) throw new DomainRuleException("gateway.id_invalid", "网关标识无效。");
        var id = DocumentData.StableId(gateway); var current = await documents.FindAsync(tenant, AuthorizationKind, id, ct);
        var revision = current?.Revision ?? 0;
        if (!await documents.TrySaveAsync(new(id, tenant, AuthorizationKind, gateway, enabled ? "Enabled" : "Disabled", null,
            DocumentData.Write(new { gatewayId = gateway }), revision + 1, clock.GetUtcNow()), revision, ct))
            throw new DomainRuleException("gateway.authorization_conflict", "网关授权已变更，请重试。");
    }
    public ValueTask<PlatformDocument?> AssignmentAsync(Guid tenant, Guid device, CancellationToken ct = default) =>
        documents.FindAsync(tenant, AssignmentKind, device, ct);
    public async ValueTask<PlatformDocument> AssignAsync(Guid tenant, Guid device, string gateway, long expectedRevision, CancellationToken ct = default)
    {
        if (!await IsAuthorizedAsync(tenant, gateway, ct)) throw new DomainRuleException("gateway.tenant_not_authorized", "该网关尚未获准接入此组织。");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var current = await AssignmentAsync(tenant, device, ct);
            var data = current?.Read<DeviceGatewayAssignment>();
            if ((data?.AssignmentRevision ?? 0) != expectedRevision) throw new DomainRuleException("gateway.assignment_conflict", "采集归属已变更，请刷新。");
            var assignment = (data ?? new DeviceGatewayAssignment(gateway)) with { GatewayId = gateway, AssignmentRevision = expectedRevision + 1 };
            var revision = current?.Revision ?? 0;
            var row = new PlatformDocument(device, tenant, AssignmentKind, "设备采集归属", "Assigned", null,
                DocumentData.Write(assignment), revision + 1, clock.GetUtcNow(), device);
            if (await documents.TrySaveAsync(row, revision, ct)) return row;
        }
        throw new DomainRuleException("gateway.assignment_conflict", "采集归属正在更新，请稍后重试。");
    }
    public async ValueTask<GatewayExecutionLease?> AcquireAsync(Guid tenant, Guid device, GatewayExecutionIdentity identity, CancellationToken ct = default)
    {
        if (identity.OfflineLease < TimeSpan.FromSeconds(15) || identity.OfflineLease > TimeSpan.FromDays(7)) throw new InvalidOperationException("网关离线租约须为15秒至7天。");
        if (!await IsAuthorizedAsync(tenant, identity.GatewayId, ct)) return null;
        var localStarted = clock.GetUtcNow(); var now = await NowAsync(ct);
        var row = await AssignmentAsync(tenant, device, ct); if (row is null) return null;
        var assignment = row.Read<DeviceGatewayAssignment>();
        if (assignment.GatewayId != identity.GatewayId) return null;
        var sameOwner = assignment.HolderGateway == identity.GatewayId && assignment.HolderSession == identity.SessionId;
        if (!sameOwner && assignment.LeaseUntil is { } until && until.AddSeconds(5) > now) return null;
        var expires = now.Add(identity.OfflineLease);
        var updated = assignment with
        {
            HolderGateway = identity.GatewayId,
            HolderSession = identity.SessionId,
            Fence = sameOwner && assignment.LeaseUntil > now ? assignment.Fence : assignment.Fence + 1,
            LeaseUntil = expires
        };
        if (!await documents.TrySaveAsync(row with { Data = DocumentData.Write(updated), Revision = row.Revision + 1, UpdatedAt = now }, row.Revision, ct)) return null;
        return new(tenant, device, identity.GatewayId, identity.SessionId, updated.Fence, expires, localStarted.Add(identity.OfflineLease).AddSeconds(-5));
    }
    public async ValueTask<bool> ValidateAsync(GatewayExecutionLease lease, CancellationToken ct = default)
    {
        if (!await IsAuthorizedAsync(lease.TenantId, lease.GatewayId, ct)) return false;
        var row = await AssignmentAsync(lease.TenantId, lease.DeviceId, ct); var value = row?.Read<DeviceGatewayAssignment>();
        return value is not null && value.GatewayId == lease.GatewayId && value.HolderGateway == lease.GatewayId
            && value.HolderSession == lease.SessionId && value.Fence == lease.Fence && value.LeaseUntil > await NowAsync(ct);
    }
    public async ValueTask ReleaseAsync(GatewayExecutionLease lease, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var row = await AssignmentAsync(lease.TenantId, lease.DeviceId, ct); if (row is null) return;
            var value = row.Read<DeviceGatewayAssignment>();
            if (value.HolderGateway != lease.GatewayId || value.HolderSession != lease.SessionId || value.Fence != lease.Fence) return;
            if (await documents.TrySaveAsync(row with
            {
                Data = DocumentData.Write(value with { HolderGateway = null, HolderSession = null, LeaseUntil = null }),
                Revision = row.Revision + 1,
                UpdatedAt = clock.GetUtcNow()
            }, row.Revision, ct)) return;
        }
        throw new DomainRuleException("gateway.release_conflict", "网关租约正在更新，停止确认需要重试。");
    }
}
