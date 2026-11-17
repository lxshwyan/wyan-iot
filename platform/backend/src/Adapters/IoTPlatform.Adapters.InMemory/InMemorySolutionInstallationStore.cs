using IoTPlatform.Modules.Solutions;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemorySolutionInstallationStore : ISolutionInstallationStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid TenantId, string PackageId, string PackageVersion), SolutionInstallation> _values = [];

    public ValueTask<SolutionInstallation> GetOrCreateAsync(
        SolutionInstallation candidate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var key = Key(candidate);
            if (_values.TryGetValue(key, out var current))
            {
                return ValueTask.FromResult(current);
            }

            _values.Add(key, candidate);
            return ValueTask.FromResult(candidate);
        }
    }

    public ValueTask<SolutionInstallation?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(
                _values.GetValueOrDefault((tenantId, packageId, packageVersion)));
        }
    }

    public ValueTask<IReadOnlyList<SolutionInstallation>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<SolutionInstallation>>(
                _values.Values
                    .Where(item => item.TenantId == tenantId)
                    .OrderByDescending(item => item.UpdatedAt)
                    .ToArray());
        }
    }

    public ValueTask<bool> TryUpdateAsync(
        SolutionInstallation installation,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var key = Key(installation);
            if (!_values.TryGetValue(key, out var current)
                || current.Id != installation.Id
                || current.Revision != expectedRevision)
            {
                return ValueTask.FromResult(false);
            }

            _values[key] = installation;
            return ValueTask.FromResult(true);
        }
    }

    private static (Guid, string, string) Key(SolutionInstallation value) =>
        (value.TenantId, value.PackageId, value.PackageVersion);
}
