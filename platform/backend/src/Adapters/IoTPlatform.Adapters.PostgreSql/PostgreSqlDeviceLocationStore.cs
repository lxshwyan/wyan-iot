using IoTPlatform.Modules.Fleet;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlDeviceLocationStore(PostgreSqlOptions options) : IDeviceLocationStore
{
    private readonly TenantDocumentPersistence _locations = new(options, TenantDocumentKind.DeviceLocation);
    private readonly TenantDocumentPersistence _settings = new(options, TenantDocumentKind.MapSettings);
    public ValueTask<DeviceLocation?> FindAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default) =>
        _locations.FindAsync<DeviceLocation>(tenantId, deviceId, cancellationToken);
    public ValueTask<IReadOnlyList<DeviceLocation>> ListAsync(Guid tenantId, Guid? afterDeviceId, int limit, CancellationToken cancellationToken = default) =>
        _locations.ListAsync<DeviceLocation>(tenantId, afterDeviceId, Math.Clamp(limit, 1, 501), cancellationToken);
    public ValueTask<bool> TrySaveAsync(DeviceLocation location, long expectedRevision, CancellationToken cancellationToken = default) =>
        _locations.TrySaveAsync(location.TenantId, location.DeviceId, location, location.Revision, expectedRevision, cancellationToken);
    public ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid deviceId, long expectedRevision, CancellationToken cancellationToken = default) =>
        _locations.TryDeleteAsync(tenantId, deviceId, expectedRevision, cancellationToken);
    public ValueTask<TenantMapSettings?> GetSettingsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        _settings.FindAsync<TenantMapSettings>(tenantId, tenantId, cancellationToken);
    public ValueTask<bool> TrySaveSettingsAsync(TenantMapSettings settings, long expectedRevision, CancellationToken cancellationToken = default) =>
        _settings.TrySaveAsync(settings.TenantId, settings.TenantId, settings, settings.Revision, expectedRevision, cancellationToken);
}
