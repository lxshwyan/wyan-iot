using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryDeviceDiagnosticStore : IDeviceDiagnosticStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DeviceDiagnosticSession> _sessions = [];
    private readonly Dictionary<Guid, List<DeviceDiagnosticTrace>> _traces = [];

    public ValueTask AddAsync(
        DeviceDiagnosticSession session,
        int tenantActiveLimit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_sessions.Values.Any(item => item.TenantId == session.TenantId
                && item.DeviceId == session.DeviceId && item.IsCapturing(session.CreatedAt)))
            {
                throw new DomainRuleException("diagnostics.device_session_exists", "该设备已有进行中的诊断会话。");
            }
            if (_sessions.Values.Count(item => item.TenantId == session.TenantId && item.IsCapturing(session.CreatedAt)) >= tenantActiveLimit)
                throw new DomainRuleException("diagnostics.tenant_capacity_reached", $"每个租户最多同时运行 {tenantActiveLimit} 个诊断会话。");
            _sessions.Add(session.Id, session);
            _traces.Add(session.Id, []);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<DeviceDiagnosticSession?> FindAsync(
        Guid tenantId,
        Guid sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _sessions.GetValueOrDefault(sessionId);
            return ValueTask.FromResult(value?.TenantId == tenantId && value.PurgeAt > now ? value : null);
        }
    }

    public ValueTask<IReadOnlyList<DeviceDiagnosticSession>> ListAsync(
        Guid tenantId,
        int limit,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceDiagnosticSession>>(_sessions.Values
                .Where(item => item.TenantId == tenantId && item.PurgeAt > now)
                .OrderByDescending(item => item.CreatedAt)
                .Take(limit)
                .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<DeviceDiagnosticTrace>> ListTracesAsync(
        Guid tenantId,
        Guid sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var session) || session.TenantId != tenantId || session.PurgeAt <= now)
                return ValueTask.FromResult<IReadOnlyList<DeviceDiagnosticTrace>>([]);
            return ValueTask.FromResult<IReadOnlyList<DeviceDiagnosticTrace>>(_traces[sessionId].ToArray());
        }
    }

    public ValueTask<DeviceDiagnosticSession> StopAsync(
        Guid tenantId,
        Guid sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var session) || session.TenantId != tenantId)
                throw new ResourceNotFoundException("diagnostics.session_not_found", "诊断会话不存在或已超过保留期。");
            if (session.Status == DeviceDiagnosticSessionStatus.Running)
            {
                session = session with { Status = DeviceDiagnosticSessionStatus.Stopped, EndedAt = now };
                _sessions[sessionId] = session;
            }
            return ValueTask.FromResult(session);
        }
    }

    public ValueTask<DiagnosticAppendOutcome> AppendToActiveAsync(
        DeviceDiagnosticCapture capture,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var session = _sessions.Values
                .Where(item => item.TenantId == capture.TenantId && item.DeviceId == capture.DeviceId && item.IsCapturing(now))
                .OrderByDescending(item => item.CreatedAt)
                .FirstOrDefault();
            if (session is null) return ValueTask.FromResult(DiagnosticAppendOutcome.NoActiveSession);

            var sequence = session.EntryCount + 1L;
            _traces[session.Id].Add(new DeviceDiagnosticTrace(
                capture.Id, session.Id, capture.TenantId, capture.DeviceId, sequence,
                capture.OperationKind, capture.CorrelationId, capture.PointIds.ToArray(),
                capture.RequestFrame, capture.ResponseFrame, capture.DecodedPayload,
                capture.TransformedPayload, capture.DurationMilliseconds, capture.Succeeded,
                capture.ErrorCode, capture.ErrorMessage, capture.CapturedAt));
            var capacityReached = sequence >= session.MaxEntries;
            _sessions[session.Id] = session with
            {
                EntryCount = (int)sequence,
                Status = capacityReached ? DeviceDiagnosticSessionStatus.CapacityReached : session.Status,
                EndedAt = capacityReached ? now : session.EndedAt,
            };
            return ValueTask.FromResult(capacityReached
                ? DiagnosticAppendOutcome.CapacityReached
                : DiagnosticAppendOutcome.Appended);
        }
    }

    public ValueTask<int> PurgeAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var ids = _sessions.Values.Where(item => item.PurgeAt <= now).Select(item => item.Id).ToArray();
            foreach (var id in ids)
            {
                _sessions.Remove(id);
                _traces.Remove(id);
            }
            return ValueTask.FromResult(ids.Length);
        }
    }

    public ValueTask<IReadOnlyList<ActiveDiagnosticTarget>> ListActiveTargetsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<ActiveDiagnosticTarget>>(_sessions.Values
                .Where(item => item.IsCapturing(now))
                .Select(item => new ActiveDiagnosticTarget(item.TenantId, item.DeviceId))
                .Distinct()
                .ToArray());
        }
    }
}
