using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Diagnostics;

public interface IDeviceDiagnosticStore
{
    ValueTask AddAsync(DeviceDiagnosticSession session, int tenantActiveLimit, CancellationToken cancellationToken = default);
    ValueTask<DeviceDiagnosticSession?> FindAsync(Guid tenantId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceDiagnosticSession>> ListAsync(Guid tenantId, int limit, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceDiagnosticTrace>> ListTracesAsync(Guid tenantId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<DeviceDiagnosticSession> StopAsync(Guid tenantId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<DiagnosticAppendOutcome> AppendToActiveAsync(DeviceDiagnosticCapture capture, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<ActiveDiagnosticTarget>> ListActiveTargetsAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<int> PurgeAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
}

public sealed record ActiveDiagnosticTarget(Guid TenantId, Guid DeviceId);

public sealed class DeviceDiagnosticService(
    IDeviceDiagnosticStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public const int TenantActiveSessionLimit = 5;

    public async ValueTask<DeviceDiagnosticSession> StartAsync(
        Guid tenantId,
        Guid deviceId,
        string createdBy,
        int durationSeconds = 300,
        int maxEntries = 200,
        CancellationToken cancellationToken = default)
    {
        var session = DeviceDiagnosticSession.Create(
            ids.NewGuid(), tenantId, deviceId, createdBy, durationSeconds, maxEntries, timeProvider.GetUtcNow());
        await store.AddAsync(session, TenantActiveSessionLimit, cancellationToken);
        return session;
    }

    public async ValueTask<DeviceDiagnosticSession> GetRequiredAsync(
        Guid tenantId,
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, sessionId, timeProvider.GetUtcNow(), cancellationToken)
        ?? throw new ResourceNotFoundException("diagnostics.session_not_found", "诊断会话不存在或已超过保留期。");

    public ValueTask<IReadOnlyList<DeviceDiagnosticSession>> ListAsync(
        Guid tenantId,
        int limit = 100,
        CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, Math.Clamp(limit, 1, 200), timeProvider.GetUtcNow(), cancellationToken);

    public async ValueTask<IReadOnlyList<DeviceDiagnosticTrace>> ListTracesAsync(
        Guid tenantId,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        await GetRequiredAsync(tenantId, sessionId, cancellationToken);
        return await store.ListTracesAsync(tenantId, sessionId, timeProvider.GetUtcNow(), cancellationToken);
    }

    public ValueTask<DeviceDiagnosticSession> StopAsync(
        Guid tenantId,
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        store.StopAsync(tenantId, sessionId, timeProvider.GetUtcNow(), cancellationToken);

    public ValueTask<int> PurgeAsync(CancellationToken cancellationToken = default) =>
        store.PurgeAsync(timeProvider.GetUtcNow(), cancellationToken);
}

public sealed class DeviceDiagnosticCaptureService(
    IDeviceDiagnosticStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public ValueTask<DiagnosticAppendOutcome> RecordAsync(
        Guid tenantId,
        Guid deviceId,
        DeviceDiagnosticOperationKind operationKind,
        string? correlationId,
        IReadOnlyList<string> pointIds,
        byte[]? requestFrame,
        byte[]? responseFrame,
        object? decodedPayload,
        object? transformedPayload,
        double durationMilliseconds,
        bool succeeded,
        string? errorCode,
        string? errorMessage,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(operationKind))
            throw new DomainRuleException("diagnostics.operation_invalid", "诊断操作类型无效。");
        if (durationMilliseconds is < 0 or > 3_600_000)
            throw new DomainRuleException("diagnostics.duration_invalid", "诊断操作耗时无效。");
        var points = (pointIds ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).Distinct(StringComparer.Ordinal).Take(500).ToArray();
        var capture = new DeviceDiagnosticCapture(
            ids.NewGuid(), tenantId, deviceId, operationKind,
            DiagnosticSanitizer.SafeText(correlationId, 128), points,
            DiagnosticSanitizer.FormatFrame(requestFrame),
            DiagnosticSanitizer.FormatFrame(responseFrame),
            DiagnosticSanitizer.FormatPayload(decodedPayload),
            DiagnosticSanitizer.FormatPayload(transformedPayload),
            Math.Round(durationMilliseconds, 3), succeeded,
            DiagnosticSanitizer.SafeText(errorCode, 200),
            DiagnosticSanitizer.SafeText(errorMessage),
            timeProvider.GetUtcNow());
        return store.AppendToActiveAsync(capture, capture.CapturedAt, cancellationToken);
    }
}
