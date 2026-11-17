using IoTPlatform.Modules.DriverRuntime;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryGatewayRuntimeStore : IGatewayRuntimeStore
{
    private readonly Dictionary<string, GatewayRuntimeReport> _reports = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public ValueTask UpsertAsync(
        GatewayRuntimeReport report,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _reports[report.GatewayId] = report with
            {
                Manifests = report.Manifests.ToArray(),
                Instances = report.Instances.ToArray(),
            };
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<GatewayRuntimeReport>> ListActiveAsync(
        DateTimeOffset heartbeatSince,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<GatewayRuntimeReport>>(
                _reports.Values
                    .Where(report => report.HeartbeatAt >= heartbeatSince)
                    .OrderBy(report => report.GatewayId, StringComparer.Ordinal)
                    .ToArray());
        }
    }
}
