using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryProductProfileStore : IProductProfileStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, ProductProfile> _profiles = [];

    public ValueTask AddAsync(ProductProfile profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            var duplicate = _profiles.Values.Any(existing =>
                existing.TenantId == profile.TenantId
                && string.Equals(existing.Manufacturer, profile.Manufacturer, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.Model, profile.Model, StringComparison.OrdinalIgnoreCase)
                && existing.Version == profile.Version);

            if (duplicate)
            {
                throw new DomainRuleException("product.profile_duplicate", "相同厂商、型号和版本的产品 Profile 已存在。");
            }

            _profiles.Add(profile.Id, profile);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<ProductProfile?> FindAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var profile = _profiles.GetValueOrDefault(id);
            return ValueTask.FromResult(profile?.TenantId == tenantId ? profile : null);
        }
    }

    public ValueTask UpdateAsync(
        ProductProfile profile,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_profiles.TryGetValue(profile.Id, out var existing)
                || existing.TenantId != profile.TenantId)
            {
                throw new ResourceNotFoundException("product.not_found", $"产品 {profile.Id} 不存在。");
            }

            if (existing.Revision != expectedRevision)
            {
                throw new DomainRuleException(
                    "product.revision_conflict",
                    "Profile 已被其他请求修改，请刷新后重试。");
            }

            if (_profiles.Values.Any(item => item.Id != profile.Id && item.TenantId == profile.TenantId
                && string.Equals(item.Manufacturer, profile.Manufacturer, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Model, profile.Model, StringComparison.OrdinalIgnoreCase) && item.Version == profile.Version))
                throw new DomainRuleException("product.profile_duplicate", "同一租户内相同厂商、型号和版本的产品已存在。");
            _profiles[profile.Id] = profile;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<ProductProfile>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<ProductProfile>>(
                _profiles.Values
                    .Where(profile => profile.TenantId == tenantId)
                    .OrderBy(profile => profile.Name, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<ProductProfile>> ListPageAsync(Guid tenantId, int offset, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<ProductProfile>>(_profiles.Values.Where(profile => profile.TenantId == tenantId).OrderBy(profile => profile.Name, StringComparer.Ordinal).ThenBy(profile => profile.Id).Skip(offset).Take(limit).ToArray());
    }

    public ValueTask<IReadOnlyList<ProductProfile>> ListVersionsAsync(
        Guid tenantId,
        Guid profileKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<ProductProfile>>(
                _profiles.Values
                    .Where(profile => profile.TenantId == tenantId && profile.ProfileKey == profileKey)
                    .OrderBy(profile => profile.Version)
                    .ToArray());
        }
    }
}
