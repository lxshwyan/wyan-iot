using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryDeviceCommissioningStore : IDeviceCommissioningStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DeviceCommissioningRun> _runs = [];

    public ValueTask AddAsync(
        DeviceCommissioningRun run,
        int tenantActiveLimit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_runs.Values.Any(item => item.TenantId == run.TenantId
                && item.DeviceId == run.DeviceId && !item.IsTerminal && item.ExpiresAt > run.CreatedAt))
            {
                throw new DomainRuleException("commissioning.device_run_exists", "该设备已有排队或执行中的现场调试任务。");
            }
            if (_runs.Values.Count(item => item.TenantId == run.TenantId
                    && !item.IsTerminal && item.ExpiresAt > run.CreatedAt) >= tenantActiveLimit)
            {
                throw new DomainRuleException("commissioning.tenant_capacity_reached", $"每个租户最多同时运行 {tenantActiveLimit} 个现场调试任务。");
            }
            _runs.Add(run.Id, run);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<DeviceCommissioningRun?> FindAsync(
        Guid tenantId,
        Guid runId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var run = _runs.GetValueOrDefault(runId);
            return ValueTask.FromResult(run?.TenantId == tenantId && run.PurgeAt > now ? run : null);
        }
    }

    public ValueTask<IReadOnlyList<DeviceCommissioningRun>> ListAsync(
        Guid tenantId,
        int limit,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceCommissioningRun>>(_runs.Values
                .Where(item => item.TenantId == tenantId && item.PurgeAt > now)
                .OrderByDescending(item => item.CreatedAt)
                .Take(limit)
                .ToArray());
        }
    }

    public ValueTask<DeviceCommissioningRun?> TryClaimNextAsync(
        string gatewayId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var run = _runs.Values
                .Where(item => item.Status == DeviceCommissioningStatus.Queued
                    && item.ExpiresAt > now
                    && string.Equals(item.AssignedGatewayId, gatewayId, StringComparison.Ordinal))
                .OrderBy(item => item.CreatedAt)
                .FirstOrDefault();
            if (run is null) return ValueTask.FromResult<DeviceCommissioningRun?>(null);
            run = run.CancellationRequested ? run.Cancel(now) : run.Claim(now);
            _runs[run.Id] = run;
            return ValueTask.FromResult<DeviceCommissioningRun?>(run);
        }
    }

    public ValueTask<DeviceCommissioningRun> SaveAsync(
        DeviceCommissioningRun run,
        string gatewayId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_runs.TryGetValue(run.Id, out var current)
                || current.TenantId != run.TenantId
                || !string.Equals(current.AssignedGatewayId, gatewayId, StringComparison.Ordinal))
            {
                throw new ResourceNotFoundException("commissioning.run_not_found", "现场调试记录不存在或不属于当前 Gateway。");
            }
            if (current.IsTerminal) return ValueTask.FromResult(current);
            var saved = run with
            {
                CancellationRequested = current.CancellationRequested || run.CancellationRequested,
                Revision = Math.Max(current.Revision, run.Revision) + 1,
            };
            _runs[run.Id] = saved;
            return ValueTask.FromResult(saved);
        }
    }

    public ValueTask<DeviceCommissioningRun> RequestCancellationAsync(
        Guid tenantId,
        Guid runId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_runs.TryGetValue(runId, out var run) || run.TenantId != tenantId || run.PurgeAt <= now)
                throw new ResourceNotFoundException("commissioning.run_not_found", "现场调试记录不存在或已超过保留期。");
            if (run.IsTerminal) return ValueTask.FromResult(run);
            run = run.Status == DeviceCommissioningStatus.Queued
                ? run.Cancel(now)
                : run with { CancellationRequested = true, Revision = run.Revision + 1 };
            _runs[runId] = run;
            return ValueTask.FromResult(run);
        }
    }

    public ValueTask<int> ExpireAndPurgeAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            foreach (var run in _runs.Values.Where(item => !item.IsTerminal && item.ExpiresAt <= now).ToArray())
            {
                var current = run;
                var activeStage = current.Stages.FirstOrDefault(stage => stage.Status == DeviceCommissioningStageStatus.Running)
                    ?? current.Stages.FirstOrDefault(stage => stage.Status == DeviceCommissioningStageStatus.Pending)
                    ?? current.Stages.Last();
                _runs[run.Id] = current.Fail(
                    activeStage.Kind, now, "commissioning.expired", "现场调试超过允许时长。",
                    "检查设备网络与协议参数后重新运行；如设备响应较慢，可选择更长的调试时限。");
            }
            var ids = _runs.Values.Where(item => item.PurgeAt <= now).Select(item => item.Id).ToArray();
            foreach (var id in ids) _runs.Remove(id);
            return ValueTask.FromResult(ids.Length);
        }
    }
}
