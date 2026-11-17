using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using System.Security.Cryptography;
using System.Text;

namespace IoTPlatform.Modules.Devices;

public sealed record CreateDeviceCommand(
    Guid TenantId,
    Guid ProductProfileId,
    Guid? ParentDeviceId,
    string Name,
    string ExternalId,
    DeviceKind Kind = DeviceKind.Device,
    string TransportConfig = "{}",
    string DeviceConfig = "{}",
    DeviceConnectionMode ConnectionMode = DeviceConnectionMode.PlatformAuthenticated, Guid? RegistrationId = null);

public sealed record DeviceListFilter(
    string? Search = null,
    Guid? ProductProfileId = null,
    DeviceKind? Kind = null,
    DeviceLifecycleStatus? LifecycleStatus = null,
    IReadOnlySet<Guid>? DeviceIds = null,
    IReadOnlySet<Guid>? ExcludedDeviceIds = null);

public sealed record DeviceSearchPage(IReadOnlyList<Device> Items, int Total, int Page, int PageSize);

public interface IDeviceStore
{
    async ValueTask<Device?> FindByExternalIdAsync(Guid tenantId, string externalId, CancellationToken cancellationToken = default) =>
        (await ListAsync(tenantId, cancellationToken)).FirstOrDefault(device => string.Equals(device.ExternalId, externalId, StringComparison.OrdinalIgnoreCase));

    ValueTask AddAsync(Device device, CancellationToken cancellationToken = default);

    ValueTask UpdateAsync(
        Device device,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    ValueTask<Device?> FindAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<Device>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<Device>> ListPageAsync(Guid tenantId, int offset, int limit, CancellationToken cancellationToken = default);

    ValueTask<DeviceSearchPage> SearchAsync(Guid tenantId, DeviceListFilter filter, int page, int pageSize, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<Device>> ListChildrenAsync(
        Guid tenantId,
        Guid parentDeviceId,
        CancellationToken cancellationToken = default);
}

public interface IDeviceCredentialStore
{
    ValueTask AddAsync(DeviceCredential credential, CancellationToken cancellationToken = default);

    ValueTask UpdateAsync(DeviceCredential credential, CancellationToken cancellationToken = default);

    ValueTask<DeviceCredential?> FindAsync(
        Guid tenantId,
        Guid credentialId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<DeviceCredential>> ListAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default);
}

public interface IDeviceConnectionStateStore
{
    ValueTask<DeviceConnectionState?> FindAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<DeviceConnectionState>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    ValueTask UpsertAsync(
        DeviceConnectionState state,
        CancellationToken cancellationToken = default);
}

public sealed class DeviceAuthenticationException(string message) : Exception(message)
{
    public string ErrorCode { get; } = "device.authentication_failed";
}

public sealed class DeviceService(
    IDeviceStore store,
    IDeviceCredentialStore credentialStore,
    IDeviceConnectionStateStore connectionStateStore,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    public const int MaximumTopologyDepth = 16;

    public async ValueTask<Device> CreateAsync(
        CreateDeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.RegistrationId is { } registrationId && await store.FindAsync(command.TenantId, registrationId, cancellationToken) is { } existing)
        {
            if (!string.Equals(existing.ExternalId, command.ExternalId, StringComparison.OrdinalIgnoreCase) || existing.ProductProfileId != command.ProductProfileId)
                throw new DomainRuleException("device.registration_conflict", "设备注册标识已用于其他设备。");
            return existing;
        }
        var connectionMode = command.ConnectionMode;
        if (command.ParentDeviceId is { } parentId)
        {
            var parent = await ValidateParentAsync(command.TenantId, parentId, cancellationToken);
            connectionMode = parent.ConnectionMode;
        }

        var device = Device.Register(
            command.RegistrationId ?? idGenerator.NewGuid(),
            command.TenantId,
            command.ProductProfileId,
            command.ParentDeviceId,
            command.Name,
            command.ExternalId,
            command.ParentDeviceId is null ? command.Kind : DeviceKind.Child,
            command.TransportConfig,
            command.DeviceConfig,
            timeProvider.GetUtcNow(),
            connectionMode);

        await store.AddAsync(device, cancellationToken);
        await connectionStateStore.UpsertAsync(
            DeviceConnectionState.Create(device.TenantId, device.Id, timeProvider.GetUtcNow()),
            cancellationToken);
        return device;
    }

    public async ValueTask<Device> GetRequiredAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, id, cancellationToken)
        ?? throw new ResourceNotFoundException("device.not_found", $"设备 {id} 不存在。");

    public ValueTask<IReadOnlyList<Device>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, cancellationToken);

    public async ValueTask<CursorPage<Device>> ListPageAsync(Guid tenantId, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        var offset = OffsetCursor.Decode(cursor);
        var values = await store.ListPageAsync(tenantId, offset, limit + 1, cancellationToken);
        var hasMore = values.Count > limit;
        return new CursorPage<Device>(values.Take(limit).ToArray(), hasMore ? OffsetCursor.Encode(offset + limit) : null, hasMore);
    }

    public ValueTask<DeviceSearchPage> SearchAsync(Guid tenantId, DeviceListFilter filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100 || filter.Search?.Length > 200)
            throw new DomainRuleException("device.query_invalid", "页码、每页条数或搜索内容超出允许范围。");
        return store.SearchAsync(tenantId, filter with { Search = filter.Search?.Trim() }, page, pageSize, cancellationToken);
    }

    public ValueTask<IReadOnlyList<Device>> ListChildrenAsync(
        Guid tenantId,
        Guid parentDeviceId,
        CancellationToken cancellationToken = default) =>
        store.ListChildrenAsync(tenantId, parentDeviceId, cancellationToken);

    public async ValueTask<Device> ActivateAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var device = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(device, expectedRevision);
        if (device.ParentDeviceId is { } parentId && (await GetRequiredAsync(tenantId, parentId, cancellationToken)).LifecycleStatus != DeviceLifecycleStatus.Active)
            throw new DomainRuleException("device.parent_not_active", "请先激活父设备，再激活子设备。");
        var now = timeProvider.GetUtcNow();
        var credentials = await credentialStore.ListAsync(tenantId, id, cancellationToken);
        var updated = device.Activate(now, credentials.Any(credential => credential.IsActive(now)));
        await store.UpdateAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<Device> DisableAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var device = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(device, expectedRevision);
        var updated = device.Disable();
        await store.UpdateAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<Device> DecommissionAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var device = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(device, expectedRevision);
        if ((await store.ListChildrenAsync(tenantId, id, cancellationToken)).Any(child =>
            child.LifecycleStatus != DeviceLifecycleStatus.Decommissioned))
        {
            throw new DomainRuleException(
                "device.active_children_exist",
                "退役父设备前必须先退役其子设备。");
        }

        var now = timeProvider.GetUtcNow();
        var updated = device.Decommission(now);
        await store.UpdateAsync(updated, expectedRevision, cancellationToken);
        foreach (var credential in await credentialStore.ListAsync(tenantId, id, cancellationToken))
        {
            await credentialStore.UpdateAsync(credential.Revoke(now), cancellationToken);
        }

        var connection = await connectionStateStore.FindAsync(tenantId, id, cancellationToken)
            ?? DeviceConnectionState.Create(tenantId, id, now);
        await connectionStateStore.UpsertAsync(connection.MarkOffline(connection.SessionId, now), cancellationToken);
        return updated;
    }

    public async ValueTask<Device> ReplaceConfigurationAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        string name,
        string transportConfig,
        string deviceConfig,
        CancellationToken cancellationToken = default,
        Guid? productProfileId = null)
    {
        var device = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(device, expectedRevision);
        var updated = device.ReplaceConfiguration(name, transportConfig, deviceConfig, productProfileId);
        await store.UpdateAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<Device> BindProfileAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        Guid productProfileId,
        CancellationToken cancellationToken = default)
    {
        var device = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(device, expectedRevision);
        var updated = device.BindProfile(productProfileId);
        await store.UpdateAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<IssuedDeviceCredential> IssueCredentialAsync(
        Guid tenantId,
        Guid deviceId,
        DeviceCredentialType type,
        string keyId,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken = default)
    {
        var device = await GetRequiredAsync(tenantId, deviceId, cancellationToken);
        if (device.LifecycleStatus == DeviceLifecycleStatus.Decommissioned)
        {
            throw new DomainRuleException(
                "device.decommissioned_immutable",
                "已退役设备不能签发新凭证。");
        }

        var issued = DeviceCredential.Issue(
            idGenerator.NewGuid(),
            tenantId,
            deviceId,
            type,
            keyId,
            expiresAt,
            timeProvider.GetUtcNow());
        await credentialStore.AddAsync(issued.Credential, cancellationToken);
        return issued;
    }

    public async ValueTask<DeviceCredential> RevokeCredentialAsync(
        Guid tenantId,
        Guid deviceId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        await GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var credential = await credentialStore.FindAsync(tenantId, credentialId, cancellationToken)
            ?? throw new ResourceNotFoundException(
                "device.credential_not_found",
                "设备凭证不存在。");
        if (credential.DeviceId != deviceId)
        {
            throw new ResourceNotFoundException(
                "device.credential_not_found",
                "设备凭证不存在。");
        }

        var revoked = credential.Revoke(timeProvider.GetUtcNow());
        await credentialStore.UpdateAsync(revoked, cancellationToken);
        return revoked;
    }

    public ValueTask<IReadOnlyList<DeviceCredential>> ListCredentialsAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default) =>
        credentialStore.ListAsync(tenantId, deviceId, cancellationToken);

    public async ValueTask<Device> AuthenticateAsync(
        Guid tenantId,
        Guid deviceId,
        string keyId,
        string secret,
        CancellationToken cancellationToken = default)
    {
        var device = await store.FindAsync(tenantId, deviceId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var credentials = device is null
            ? []
            : await credentialStore.ListAsync(tenantId, deviceId, cancellationToken);
        var credential = credentials.FirstOrDefault(candidate =>
            string.Equals(candidate.KeyId, keyId, StringComparison.OrdinalIgnoreCase));
        var valid = credential is not null && credential.IsActive(now) && credential.Verify(secret);
        if (!valid || device?.LifecycleStatus != DeviceLifecycleStatus.Active)
        {
            PerformDummyVerification(secret);
            throw new DeviceAuthenticationException("设备身份验证失败。");
        }
        return device;
    }

    public async ValueTask<DeviceConnectionState> GetConnectionStateAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        await GetRequiredAsync(tenantId, deviceId, cancellationToken);
        return await connectionStateStore.FindAsync(tenantId, deviceId, cancellationToken)
            ?? DeviceConnectionState.Create(tenantId, deviceId, timeProvider.GetUtcNow());
    }

    public ValueTask<IReadOnlyList<DeviceConnectionState>> ListConnectionStatesAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        connectionStateStore.ListAsync(tenantId, cancellationToken);

    public async ValueTask<DeviceConnectionState> RecordOnlineAsync(
        Guid tenantId,
        Guid deviceId,
        string sessionId,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        await GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var current = await connectionStateStore.FindAsync(tenantId, deviceId, cancellationToken)
            ?? DeviceConnectionState.Create(tenantId, deviceId, now);
        var updated = current.MarkOnline(sessionId, observedAt, now);
        await connectionStateStore.UpsertAsync(updated, cancellationToken);
        return updated;
    }

    private async ValueTask<Device> ValidateParentAsync(
        Guid tenantId,
        Guid parentId,
        CancellationToken cancellationToken)
    {
        var currentId = parentId;
        Device? directParent = null;
        for (var depth = 1; depth <= MaximumTopologyDepth; depth++)
        {
            var current = await store.FindAsync(tenantId, currentId, cancellationToken)
                ?? throw new ResourceNotFoundException(
                    "device.parent_not_found",
                    $"父设备 {currentId} 不存在。");
            if (current.LifecycleStatus == DeviceLifecycleStatus.Decommissioned)
            {
                throw new DomainRuleException(
                    "device.parent_decommissioned",
                    "不能在已退役设备下创建设备。");
            }
            directParent ??= current;

            if (current.ParentDeviceId is not { } ancestorId)
            {
                return directParent;
            }

            currentId = ancestorId;
        }

        throw new DomainRuleException(
            "device.topology_depth_exceeded",
            $"设备拓扑不能超过 {MaximumTopologyDepth} 层。");
    }

    private static void EnsureRevision(Device device, long expectedRevision)
    {
        if (device.Revision != expectedRevision)
        {
            throw new DomainRuleException(
                "device.revision_conflict",
                "设备已被其他请求修改，请刷新后重试。");
        }
    }

    private static void PerformDummyVerification(string secret)
    {
        var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        Span<byte> expected = stackalloc byte[32];
        CryptographicOperations.FixedTimeEquals(supplied, expected);
    }
}
