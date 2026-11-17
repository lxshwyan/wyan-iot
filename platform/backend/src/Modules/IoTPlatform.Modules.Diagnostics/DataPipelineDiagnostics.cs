using System.Collections.Concurrent;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Diagnostics;

public sealed record DataPipelineStep(string Stage, string Outcome, DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt, double DurationMilliseconds, string? Code = null, string? Message = null,
    string? Input = null, string? Output = null);

public sealed record DataPipelineRecord(Guid Id, Guid TenantId, Guid? DeviceId, string Source,
    string Direction, string? DriverId, string? MessageId, string? CorrelationId, bool IdentityVerified,
    DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, DateTimeOffset? ObservedAt,
    int PointCount, string State, IReadOnlyList<DataPipelineStep> Steps);

public sealed record DataPipelineOptions(int SuccessSampleSeconds = 60, int MaximumRecordsPerDevice = 500,
    int RetentionHours = 24);

// Successes are sampled. Failures and stage summaries are bounded; payloads use the existing sanitizer.
public sealed class DataPipelineSampling
{
    internal ConcurrentDictionary<string, DateTimeOffset> Samples { get; } = new();
}

public sealed class DataPipelineDiagnostics(IPlatformDocumentStore documents, TimeProvider clock,
    DataPipelineOptions options, DataPipelineSampling? sampling = null)
{
    public const string Kind = "device-data-pipeline";
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sampled = (sampling ?? new()).Samples;

    public DataPipelineCapture Begin(string source, string direction = "Uplink", string? driverId = null,
        Guid? id = null) => new(this, clock, id ?? Guid.NewGuid(), source, direction, driverId);

    public async ValueTask<DataPipelineCapture> ResumeAsync(DataPipelineRecord record, CancellationToken cancellationToken = default)
    {
        var existing = await FindAsync(record.TenantId, record.Id, cancellationToken);
        // A locally committed final trace may be newer than its cloud Buffered snapshot.
        var latest = existing is null || (IsTerminal(record.State) && !IsTerminal(existing.State))
            || (IsTerminal(record.State) == IsTerminal(existing.State) && record.UpdatedAt > existing.UpdatedAt)
            ? record : existing;
        return new(this, clock, record.Id, record.Source, record.Direction, record.DriverId, latest);
    }

    public async ValueTask<PlatformDocumentPage> QueryAsync(Guid tenantId, PlatformDocumentQuery query,
        CancellationToken cancellationToken = default) => await documents.QueryAsync(tenantId, Kind,
            query with { DueAfter = clock.GetUtcNow(), PageSize = Math.Clamp(query.PageSize, 1, 100) }, cancellationToken);

    public async ValueTask<DataPipelineRecord?> FindAsync(Guid tenantId, Guid id,
        CancellationToken cancellationToken = default)
    {
        var row = await documents.FindAsync(tenantId, Kind, id, cancellationToken);
        return row?.DueAt > clock.GetUtcNow() ? row.Read<DataPipelineRecord>() : null;
    }

    public ValueTask<int> PurgeExpiredAsync(CancellationToken cancellationToken = default) =>
        DiagnosticDocumentRetention.PurgeAsync(documents, Kind, clock.GetUtcNow(), cancellationToken);

    private static bool IsTerminal(string state) => state is "Stored" or "StoredLate" or "Duplicate" or "Acknowledged" or "CommandSucceeded";

    internal async ValueTask<bool> SaveAsync(DataPipelineRecord record, CancellationToken cancellationToken)
    {
        if (record.TenantId == Guid.Empty || record.DeviceId is null || record.DeviceId == Guid.Empty) return false;
        var now = clock.GetUtcNow();
        var existing = await documents.FindAsync(record.TenantId, Kind, record.Id, cancellationToken);
        if (existing is not null && record.State == "Buffered" && existing.State != "Buffered") return false;
        if (existing is not null && IsTerminal(existing.State) && !IsTerminal(record.State)) return false;
        if (existing?.State == "CommandSucceeded" && record.State == "AwaitingDeviceReply") return false;
        var failure = record.Steps.Any(step => step.Outcome == "Failed");
        // At most one unverified attempt per device/minute; never persist its payload or claimed message identity.
        var failedStep = record.Steps.LastOrDefault(step => step.Outcome == "Failed");
        var bucket = record.IdentityVerified ? (failure ? $"failure/{failedStep?.Stage}/{failedStep?.Code}" : "success") : "unverified";
        var key = $"{record.TenantId:N}/{record.DeviceId:N}/{record.Source}/{record.Direction}/{bucket}";
        var interval = record.IdentityVerified && failure ? TimeSpan.FromSeconds(1)
            : TimeSpan.FromSeconds(Math.Max(1, options.SuccessSampleSeconds));
        while (existing is null)
        {
            if (_sampled.TryGetValue(key, out var last))
            {
                if (now - last < interval) return false;
                if (!_sampled.TryUpdate(key, now, last)) continue;
            }
            else if (!_sampled.TryAdd(key, now)) continue;
            break;
        }
        if (_sampled.Count > 20_000)
            foreach (var stale in _sampled.OrderBy(item => item.Value).Take(_sampled.Count - 20_000))
                _sampled.TryRemove(stale.Key, out _);

        var clean = record with
        {
            MessageId = record.IdentityVerified ? DiagnosticSanitizer.SafeText(record.MessageId, 200) : null,
            CorrelationId = record.IdentityVerified ? DiagnosticSanitizer.SafeText(record.CorrelationId, 200) : null,
            Steps = record.Steps.Take(24).Select(step => step with
            {
                Code = DiagnosticSanitizer.SafeText(step.Code, 200),
                Message = DiagnosticSanitizer.SafeText(step.Message),
                Input = record.IdentityVerified ? step.Input : null,
                Output = record.IdentityVerified ? step.Output : null,
            }).ToArray(),
        };
        var revision = existing?.Revision ?? 0;
        var name = $"{clean.Source} {clean.Direction} {clean.MessageId ?? clean.Id.ToString("N")} {clean.CorrelationId}";
        var row = new PlatformDocument(clean.Id, clean.TenantId, Kind, name[..Math.Min(200, name.Length)],
            clean.State, now.AddHours(Math.Clamp(options.RetentionHours, 1, 168)), DocumentData.Write(clean),
            revision + 1, now, clean.DeviceId);
        bool saved;
        try { saved = await documents.TrySaveAsync(row, revision, cancellationToken); }
        catch { if (existing is null) _sampled.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, now)); throw; }
        if (!saved && existing is null) _sampled.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, now));
        // Per-device retention also removes expired records when that device is active.
        var all = await documents.QueryAsync(row.TenantId, Kind,
            new PlatformDocumentQuery(PageSize: 1000, ParentId: row.ParentId, DataProjection: "None"), cancellationToken);
        foreach (var old in all.Items.Skip(Math.Clamp(options.MaximumRecordsPerDevice, 20, 500)))
            await documents.TryDeleteAsync(old.TenantId, Kind, old.Id, old.Revision, cancellationToken);
        return saved;
    }
}

public sealed class DataPipelineCapture
{
    private readonly DataPipelineDiagnostics _owner;
    private readonly TimeProvider _clock;
    private readonly List<DataPipelineStep> _steps = [];
    private DataPipelineRecord _record;
    private DateTimeOffset _stageStartedAt;
    public string Stage { get; private set; } = "Receive";
    public Guid Id => _record.Id;
    public bool Recorded { get; private set; }

    internal DataPipelineCapture(DataPipelineDiagnostics owner, TimeProvider clock, Guid id,
        string source, string direction, string? driverId, DataPipelineRecord? record = null)
    {
        _owner = owner; _clock = clock; _stageStartedAt = clock.GetUtcNow();
        _record = new(id, Guid.Empty, null, source, direction, driverId, null, null, false,
            _stageStartedAt, _stageStartedAt, null, 0, "Running", []);
        if (record is not null) { _record = record; _steps.AddRange(record.Steps.Take(24)); }
    }

    public void Identify(Guid tenantId, Guid deviceId, bool verified, string? messageId = null,
        string? correlationId = null, DateTimeOffset? observedAt = null, int pointCount = 0) => _record = _record with
        {
            TenantId = tenantId,
            DeviceId = deviceId,
            IdentityVerified = verified,
            MessageId = messageId,
            CorrelationId = correlationId,
            ObservedAt = observedAt,
            PointCount = pointCount,
        };

    public void Start(string stage) { Stage = stage; _stageStartedAt = _clock.GetUtcNow(); }

    public void Complete(string outcome = "Succeeded", object? input = null, object? output = null,
        string? code = null, string? message = null)
    {
        var now = _clock.GetUtcNow();
        // Keep ingress stages and the most recent attempts, including the final receipt.
        if (_steps.Count >= 24) _steps.RemoveAt(8);
        _steps.Add(new(Stage, outcome, _stageStartedAt, now,
                Math.Max(0, (now - _stageStartedAt).TotalMilliseconds), code, message,
                input is null ? null : DiagnosticSanitizer.FormatPayload(input),
                output is null ? null : DiagnosticSanitizer.FormatPayload(output)));
    }

    public void Fail(Exception exception)
    {
        var code = exception switch
        {
            DomainRuleException domain => domain.ErrorCode,
            ResourceNotFoundException missing => missing.ErrorCode,
            JsonException => "pipeline.payload_invalid",
            TimeoutException => "pipeline.timeout",
            OperationCanceledException => "pipeline.cancelled",
            _ => "pipeline.stage_failed",
        };
        Fail(code, exception is DomainRuleException or ResourceNotFoundException or JsonException
            ? exception.Message : "该阶段失败，请根据追踪编号检查服务或连接状态。");
    }

    public void Fail(string code, string message)
    {
        if (code.Contains("observed_at", StringComparison.Ordinal)) Stage = "Time";
        else if (code is "mqtt.payload_invalid" or "pipeline.payload_invalid") Stage = "Decode";
        else if (code.Contains("authentication", StringComparison.Ordinal) || code.Contains("credential", StringComparison.Ordinal)
            || code.Contains("identity", StringComparison.Ordinal) || code.Contains("topology", StringComparison.Ordinal)) Stage = "Authenticate";
        Complete("Failed", code: code, message: message);
    }

    public async ValueTask SaveAsync(string state, CancellationToken cancellationToken = default) =>
        Recorded = await _owner.SaveAsync(_record with { UpdatedAt = _clock.GetUtcNow(), State = state, Steps = _steps.ToArray() }, cancellationToken);

    public DataPipelineRecord Snapshot(string state) => _record with { UpdatedAt = _clock.GetUtcNow(), State = state, Steps = _steps.ToArray() };
}
