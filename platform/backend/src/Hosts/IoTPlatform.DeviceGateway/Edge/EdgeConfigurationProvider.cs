using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

public sealed class EdgeConfigurationProvider(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<EdgeConfigurationProvider> logger, EdgeDataStore? store = null, GatewayExecutionIdentity? identity = null)
{
    private EdgeConfiguration? _memory;
    private readonly Lock _executionClockGate = new();
    private DateTimeOffset _highWatermark = clock.GetUtcNow();
    public bool Offline { get; private set; }
    public bool OwnershipEnforced => identity is not null;
    public EdgeConfiguration? Current => _memory?.ConfirmedAt <= clock.GetUtcNow() && _memory?.ConfirmedAt >= clock.GetUtcNow().AddHours(-(store?.ConfigurationAgeHours ?? 72)) ? _memory : null;

    public async ValueTask<EdgeConfiguration?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var ct = timeout.Token;
            await using var scope = scopes.CreateAsyncScope();
            var tenants = scope.ServiceProvider.GetRequiredService<ITenantAccessStore>();
            var devices = scope.ServiceProvider.GetRequiredService<IDeviceStore>();
            var profiles = scope.ServiceProvider.GetRequiredService<IProductProfileStore>();
            var ownership = identity is null ? null : new GatewayOwnershipService(scope.ServiceProvider.GetRequiredService<IoTPlatform.BuildingBlocks.Application.IPlatformDocumentStore>(), clock, scope.ServiceProvider.GetService<IoTPlatform.BuildingBlocks.Application.IExecutionLeaseClock>());
            var leases = new Dictionary<Guid, GatewayExecutionLease>();
            var active = new List<Device>(); var versions = new Dictionary<(Guid, Guid), ProductProfile>();
            foreach (var tenant in await tenants.ListAllTenantsAsync(ct))
            {
                if (identity is not null && ownership is not null && !await ownership.IsAuthorizedAsync(tenant.Id, identity.GatewayId, ct)) continue;
                var rows = await devices.ListAsync(tenant.Id, ct);
                var roots = rows.Where(device => device.LifecycleStatus == DeviceLifecycleStatus.Active
                    && (identity is not null || device.ConnectionMode == DeviceConnectionMode.DriverManaged) && device.ParentDeviceId is null).Select(d => d.Id).ToHashSet();
                if (identity is not null && ownership is not null)
                {
                    if (!await ownership.IsAuthorizedAsync(tenant.Id, identity.GatewayId, ct)) continue;
                    foreach (var root in roots.ToArray())
                    {
                        var lease = await ownership.AcquireAsync(tenant.Id, root, identity, ct);
                        if (lease is null) roots.Remove(root); else leases[root] = lease;
                    }
                }
                var included = new HashSet<Guid>(roots);
                for (var depth = 0; depth < DeviceService.MaximumTopologyDepth; depth++)
                    foreach (var child in rows.Where(d => d.LifecycleStatus == DeviceLifecycleStatus.Active && d.ParentDeviceId is { } parent && included.Contains(parent)))
                        included.Add(child.Id);
                foreach (var device in rows.Where(d => included.Contains(d.Id)))
                {
                    if (!versions.TryGetValue((device.TenantId, device.ProductProfileId), out var profile))
                    {
                        profile = await profiles.FindAsync(device.TenantId, device.ProductProfileId, ct);
                        if (profile is null || !profile.Published) continue;
                        versions.Add((profile.TenantId, profile.Id), profile);
                    }
                    active.Add(device);
                }
            }
            _memory = new(active, versions.Values.ToArray(), clock.GetUtcNow()) { ExecutionLeases = identity is null ? null : leases };
            try { store?.SaveConfiguration(_memory); }
            catch (Exception exception) { logger.LogWarning("Configuration cache could not be updated ({ErrorType}).", exception.GetType().Name); }
            lock (_executionClockGate) _highWatermark = clock.GetUtcNow();
            Offline = false;
            return _memory;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            Offline = true;
            logger.LogWarning("Gateway configuration source is unavailable ({ErrorType}); using last confirmed configuration when valid.", exception.GetType().Name);
            try { _memory = Current ?? store?.Configuration(); }
            catch (Exception cacheError) when (cacheError is System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or InvalidDataException)
            { logger.LogError("The confirmed edge configuration cannot be read ({ErrorType}); collection will stop until configuration is available.", cacheError.GetType().Name); _memory = null; }
            return Current;
        }
    }

    public GatewayExecutionLease? Lease(Guid deviceId) => Current?.ExecutionLeases?.GetValueOrDefault(deviceId);
    public bool CanExecute(Guid deviceId)
    {
        if (identity is null) return true;
        var now = clock.GetUtcNow();
        lock (_executionClockGate)
        {
            if (now < _highWatermark.AddSeconds(-1)) return false;
            if (now > _highWatermark) _highWatermark = now;
        }
        return Lease(deviceId) is { } lease && lease.GatewayId == identity.GatewayId && lease.SessionId == identity.SessionId && lease.LocalExpiresAt > now;
    }
    public async ValueTask ReleaseAsync(GatewayExecutionLease? lease, CancellationToken ct)
    {
        if (lease is null) return;
        await using var scope = scopes.CreateAsyncScope();
        await new GatewayOwnershipService(scope.ServiceProvider.GetRequiredService<IoTPlatform.BuildingBlocks.Application.IPlatformDocumentStore>(), clock,
            scope.ServiceProvider.GetService<IoTPlatform.BuildingBlocks.Application.IExecutionLeaseClock>()).ReleaseAsync(lease, ct);
    }

    public Device? FindDevice(Guid tenantId, Guid id) => Current?.Devices.FirstOrDefault(d => d.TenantId == tenantId && d.Id == id);
    public ProductProfile? FindProfile(Guid tenantId, Guid id) => Current?.Profiles.FirstOrDefault(p => p.TenantId == tenantId && p.Id == id);
}
