using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryProductTemplateStore : IProductTemplateStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, TenantProductTemplate> _templates = [];

    public ValueTask AddAsync(TenantProductTemplate template, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            EnsureUniqueName(template);
            _templates.Add(template.Id, template);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateAsync(TenantProductTemplate template, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var existing = GetRequired(template.TenantId, template.Id);
            EnsureRevision(existing, expectedRevision);
            EnsureUniqueName(template);
            _templates[template.Id] = template;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var existing = GetRequired(tenantId, id);
            EnsureRevision(existing, expectedRevision);
            _templates.Remove(id);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<TenantProductTemplate?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var template = _templates.GetValueOrDefault(id);
            return ValueTask.FromResult(template?.TenantId == tenantId ? template : null);
        }
    }

    public ValueTask<IReadOnlyList<TenantProductTemplate>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<TenantProductTemplate>>(
                _templates.Values.Where(item => item.TenantId == tenantId)
                    .OrderByDescending(item => item.UpdatedAt)
                    .ThenBy(item => item.Name, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    private TenantProductTemplate GetRequired(Guid tenantId, Guid id)
    {
        if (!_templates.TryGetValue(id, out var existing) || existing.TenantId != tenantId)
        {
            throw new ResourceNotFoundException("product.template_not_found", $"产品模板 {id} 不存在。");
        }

        return existing;
    }

    private void EnsureUniqueName(TenantProductTemplate candidate)
    {
        if (_templates.Values.Any(item => item.Id != candidate.Id
            && item.TenantId == candidate.TenantId
            && string.Equals(item.Name, candidate.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainRuleException("product.template_duplicate", "同一租户内的产品模板名称不能重复。");
        }
    }

    private static void EnsureRevision(TenantProductTemplate template, long expectedRevision)
    {
        if (template.Revision != expectedRevision)
        {
            throw new DomainRuleException("product.template_revision_conflict", "模板已被其他请求修改，请刷新后重试。");
        }
    }
}
