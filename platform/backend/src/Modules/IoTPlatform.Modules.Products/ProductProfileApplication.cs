using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public sealed record CreateProductProfileCommand(
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model,
    string DriverId = "unassigned",
    string DriverVersionRange = "*",
    string TransportConfigSchema = "{}",
    string DeviceConfigSchema = "{}",
    IReadOnlyList<PointDefinition>? Properties = null,
    IReadOnlyList<FunctionDefinition>? Functions = null,
    IReadOnlyList<EventDefinition>? Events = null,
    string? WidgetHints = null,
    string PlatformContractRange = "1.x",
    Guid? RequestedId = null);

public sealed record ReplaceProfileDefinitionCommand(
    Guid TenantId,
    Guid Id,
    long ExpectedRevision,
    string Name,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string? WidgetHints,
    string PlatformContractRange,
    string? Manufacturer = null,
    string? Model = null);

public interface IProductProfileStore
{
    ValueTask AddAsync(ProductProfile profile, CancellationToken cancellationToken = default);

    ValueTask UpdateAsync(
        ProductProfile profile,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    ValueTask<ProductProfile?> FindAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ProductProfile>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ProductProfile>> ListPageAsync(Guid tenantId, int offset, int limit, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ProductProfile>> ListVersionsAsync(
        Guid tenantId,
        Guid profileKey,
        CancellationToken cancellationToken = default);
}

public sealed class ProductProfileService(
    IProductProfileStore store,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    public async ValueTask<ProductProfile> CreateAsync(
        CreateProductProfileCommand command,
        CancellationToken cancellationToken = default)
    {
        var id = command.RequestedId ?? idGenerator.NewGuid();
        if (id == Guid.Empty)
        {
            throw new DomainRuleException("product.identifier_required", "产品标识不能为空。");
        }
        var profile = ProductProfile.CreateDraft(
            id,
            id,
            command.TenantId,
            command.Name,
            command.Manufacturer,
            command.Model,
            version: 1,
            command.DriverId,
            command.DriverVersionRange,
            command.TransportConfigSchema,
            command.DeviceConfigSchema,
            command.Properties ?? [],
            command.Functions ?? [],
            command.Events ?? [],
            command.WidgetHints,
            command.PlatformContractRange,
            timeProvider.GetUtcNow());

        await store.AddAsync(profile, cancellationToken);
        return profile;
    }

    public async ValueTask<ProductProfile> GetRequiredAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return await store.FindAsync(tenantId, id, cancellationToken)
            ?? throw new ResourceNotFoundException("product.not_found", $"产品 {id} 不存在。");
    }

    public ValueTask<IReadOnlyList<ProductProfile>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, cancellationToken);

    public async ValueTask<CursorPage<ProductProfile>> ListPageAsync(Guid tenantId, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        var offset = OffsetCursor.Decode(cursor);
        var values = await store.ListPageAsync(tenantId, offset, limit + 1, cancellationToken);
        var hasMore = values.Count > limit;
        return new CursorPage<ProductProfile>(values.Take(limit).ToArray(), hasMore ? OffsetCursor.Encode(offset + limit) : null, hasMore);
    }

    public ValueTask<IReadOnlyList<ProductProfile>> ListVersionsAsync(
        Guid tenantId,
        Guid profileKey,
        CancellationToken cancellationToken = default) =>
        store.ListVersionsAsync(tenantId, profileKey, cancellationToken);

    public async ValueTask<ProductProfile> ReplaceDraftDefinitionAsync(
        ReplaceProfileDefinitionCommand command,
        CancellationToken cancellationToken = default)
    {
        var existing = await GetRequiredAsync(command.TenantId, command.Id, cancellationToken);
        EnsureRevision(existing, command.ExpectedRevision);
        var updated = existing.ReplaceDraftDefinition(
            command.Name,
            command.DriverId,
            command.DriverVersionRange,
            command.TransportConfigSchema,
            command.DeviceConfigSchema,
            command.Properties,
            command.Functions,
            command.Events,
            command.WidgetHints,
            command.PlatformContractRange,
            command.Manufacturer,
            command.Model);
        await store.UpdateAsync(updated, command.ExpectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<ProductProfile> PublishAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        bool allowBreakingChanges = false,
        CancellationToken cancellationToken = default)
    {
        var existing = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(existing, expectedRevision);
        if (existing.Version > 1 && !allowBreakingChanges)
        {
            var compatibility = await CheckCompatibilityAsync(tenantId, id, cancellationToken);
            if (!compatibility.BackwardCompatible)
            {
                throw new DomainRuleException(
                    "product.incompatible_version",
                    "新版本包含不兼容变化；请修复能力定义或显式确认破坏性变更。");
            }
        }

        var published = existing.Publish(timeProvider.GetUtcNow());
        await store.UpdateAsync(published, expectedRevision, cancellationToken);
        return published;
    }

    public async ValueTask<ProductProfile> CreateNextVersionAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var source = await GetRequiredAsync(tenantId, id, cancellationToken);
        var existingVersions = await store.ListVersionsAsync(
            tenantId,
            source.ProfileKey,
            cancellationToken);
        if (existingVersions.Any(profile => profile.Version > source.Version))
        {
            throw new DomainRuleException(
                "product.newer_version_exists",
                "该 Profile 已存在更高版本。");
        }

        var next = source.CreateNextVersion(idGenerator.NewGuid(), timeProvider.GetUtcNow());
        await store.AddAsync(next, cancellationToken);
        return next;
    }

    public async ValueTask<ProductProfile> DeprecateAsync(
        Guid tenantId,
        Guid id,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var existing = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(existing, expectedRevision);
        var deprecated = existing.Deprecate();
        await store.UpdateAsync(deprecated, expectedRevision, cancellationToken);
        return deprecated;
    }

    public async ValueTask<ProfileCompatibilityReport> CheckCompatibilityAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var candidate = await GetRequiredAsync(tenantId, id, cancellationToken);
        if (candidate.Version == 1)
        {
            return new ProfileCompatibilityReport(true, []);
        }

        var versions = await store.ListVersionsAsync(tenantId, candidate.ProfileKey, cancellationToken);
        var previous = versions.SingleOrDefault(profile => profile.Version == candidate.Version - 1)
            ?? throw new ResourceNotFoundException(
                "product.previous_version_not_found",
                "找不到用于兼容性检查的上一版本。");
        return ProfileCompatibility.Compare(previous, candidate);
    }

    private static void EnsureRevision(ProductProfile profile, long expectedRevision)
    {
        if (profile.Revision != expectedRevision)
        {
            throw new DomainRuleException(
                "product.revision_conflict",
                "Profile 已被其他请求修改，请刷新后重试。");
        }
    }
}
