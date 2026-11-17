using IoTPlatform.Modules.Solutions;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemorySolutionPackageStore : ISolutionPackageStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid TenantId, string PackageId, string Version), SolutionPackageRegistration> _values = [];

    public ValueTask<SolutionPackageRegistration> GetOrCreateAsync(
        SolutionPackageRegistration candidate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var key = (candidate.TenantId, candidate.Definition.PackageId, candidate.Definition.Version);
            if (_values.TryGetValue(key, out var current))
                return ValueTask.FromResult(current);
            _values.Add(key, candidate);
            return ValueTask.FromResult(candidate);
        }
    }

    public ValueTask<SolutionPackageRegistration?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
            return ValueTask.FromResult(_values.GetValueOrDefault((tenantId, packageId, packageVersion)));
    }

    public ValueTask<IReadOnlyList<SolutionPackageRegistration>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<SolutionPackageRegistration>>(
                _values.Values
                    .Where(item => item.TenantId == tenantId)
                    .OrderBy(item => item.Definition.PackageId, StringComparer.Ordinal)
                    .ThenByDescending(item => item.Definition.Version, StringComparer.Ordinal)
                    .ToArray());
        }
    }
}
