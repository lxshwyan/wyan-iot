using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlVisualizationDashboardStore(PostgreSqlOptions options) : IVisualizationDashboardStore
{
    private readonly TenantDocumentPersistence _documents = new(options, TenantDocumentKind.Visualization);
    public ValueTask<IReadOnlyList<VisualizationDashboard>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        _documents.ListAsync<VisualizationDashboard>(tenantId, null, int.MaxValue, cancellationToken);
    public ValueTask<VisualizationDashboard?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        _documents.FindAsync<VisualizationDashboard>(tenantId, id, cancellationToken);
    public ValueTask<bool> TrySaveAsync(VisualizationDashboard dashboard, long expectedRevision, CancellationToken cancellationToken = default) =>
        _documents.TrySaveAsync(dashboard.TenantId, dashboard.Id, dashboard, dashboard.Revision, expectedRevision, cancellationToken);
    public ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default) =>
        _documents.TryDeleteAsync(tenantId, id, expectedRevision, cancellationToken);
}
