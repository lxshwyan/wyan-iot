using System.Text.Json;
using System.Threading.Channels;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Modules.Telemetry;

public sealed record TelemetryPointSample(
    string MessageId,
    Guid TenantId,
    Guid DeviceId,
    Guid? GatewayId,
    Guid ProfileId,
    int ProfileVersion,
    string PointId,
    JsonElement Value,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    TelemetryQuality Quality,
    DeviceMessageSource Source,
    string CorrelationId,
    bool Late);

public sealed record LatestPointValue(
    Guid TenantId,
    Guid DeviceId,
    string PointId,
    JsonElement Value,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    TelemetryQuality Quality,
    DeviceMessageSource Source,
    string MessageId);

public sealed record DeviceShadow(
    Guid TenantId,
    Guid DeviceId,
    IReadOnlyDictionary<string, JsonElement> Desired,
    long DesiredVersion,
    IReadOnlyDictionary<string, JsonElement> Reported,
    long ReportedVersion,
    DateTimeOffset UpdatedAt);

public sealed record TelemetryHistoryQuery(
    Guid TenantId,
    Guid DeviceId,
    string? PointId,
    DateTimeOffset From,
    DateTimeOffset To,
    int Limit,
    string? Cursor = null, Guid? ProfileId = null);

public sealed record TelemetryHistoryPage(
    IReadOnlyList<TelemetryPointSample> Items,
    string? NextCursor,
    bool HasMore);

public sealed record TelemetryAggregate(
    DateTimeOffset BucketStart,
    int Count,
    double? Minimum,
    double? Maximum,
    double? Average,
    double? Sum,
    TelemetryQuality Quality);

public sealed record DeviceEvent(
    string MessageId,
    Guid TenantId,
    Guid DeviceId,
    Guid? GatewayId,
    Guid ProfileId,
    int ProfileVersion,
    string EventType,
    JsonElement Payload,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    TelemetryQuality Quality,
    DeviceMessageSource Source,
    string CorrelationId);

public sealed record DeviceEventQuery(
    Guid TenantId,
    Guid DeviceId,
    string? EventType,
    DateTimeOffset From,
    DateTimeOffset To,
    int Limit,
    string? Cursor = null);

public sealed record DeviceEventPage(
    IReadOnlyList<DeviceEvent> Items,
    string? NextCursor,
    bool HasMore);

public interface IMessageDeduplicationStore
{
    ValueTask<bool> TryAcceptAsync(Guid tenantId, string messageId, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);
    ValueTask ReleaseAsync(Guid tenantId, string messageId, CancellationToken cancellationToken = default);
    ValueTask<int> DeleteExpiredAsync(DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default);
}

public interface ILatestDeviceStateStore
{
    ValueTask<IReadOnlySet<Guid>> GetReportedDevicesAsync(Guid tenantId, IReadOnlySet<Guid> deviceIds, CancellationToken ct);
    ValueTask<bool> ApplyAsync(LatestPointValue value, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<LatestPointValue>> GetAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default);
}

public interface IDeviceShadowStore
{
    ValueTask<DeviceShadow?> FindAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default);
    ValueTask UpsertAsync(DeviceShadow shadow, long expectedDesiredVersion, CancellationToken cancellationToken = default);
}

public interface ITelemetryTimeSeriesStore
{
    ValueTask WriteBatchAsync(IReadOnlyList<TelemetryPointSample> samples, CancellationToken cancellationToken = default);
    ValueTask<TelemetryHistoryPage> QueryAsync(TelemetryHistoryQuery query, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<TelemetryAggregate>> AggregateAsync(TelemetryHistoryQuery query, TimeSpan bucket, CancellationToken cancellationToken = default);
    ValueTask<CounterAggregation> CounterAsync(TelemetryHistoryQuery query, bool resetToZero, CancellationToken ct = default)
        => CalculatedValues.CounterAsync(this, query, resetToZero, ct);
    ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default);
}

public interface IDeviceEventStore
{
    ValueTask WriteBatchAsync(IReadOnlyList<DeviceEvent> events, CancellationToken cancellationToken = default);
    ValueTask<DeviceEventPage> QueryAsync(DeviceEventQuery query, CancellationToken cancellationToken = default);
    ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default);
}

public interface ITelemetryMessageObserver
{
    ValueTask OnAcceptedAsync(DeviceMessageEnvelope message, IngestionReceipt receipt, CancellationToken cancellationToken = default);
}

public sealed class NullTelemetryMessageObserver : ITelemetryMessageObserver
{
    public ValueTask OnAcceptedAsync(DeviceMessageEnvelope message, IngestionReceipt receipt, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}

public sealed record IngestionReceipt(
    string MessageId,
    bool Duplicate,
    bool AppliedToLatest,
    bool Late,
    DateTimeOffset ReceivedAt);

public sealed class TelemetryIngestionService(
    IMessageDeduplicationStore deduplicationStore,
    ILatestDeviceStateStore latestStateStore,
    IDeviceShadowStore shadowStore,
    ITelemetryTimeSeriesStore timeSeriesStore,
    IDeviceEventStore eventStore,
    TimeProvider timeProvider,
    IPlatformRealtimePublisher realtimePublisher,
    ITelemetryMessageObserver observer, ITelemetryWriteUnitOfWork? unitOfWork = null)
{
    public const int MaximumPointsPerMessage = 10_000;
    public static readonly TimeSpan DeduplicationWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan DriverDeduplicationWindow = TimeSpan.FromDays(8);
    public static readonly TimeSpan MaximumFutureClockSkew = TimeSpan.FromMinutes(5);

    public async ValueTask<IngestionReceipt> IngestAsync(DeviceMessageEnvelope message, CancellationToken cancellationToken = default) =>
        (await IngestBatchAsync([message], cancellationToken))[0];

    public async ValueTask<IReadOnlyList<IngestionReceipt>> IngestBatchAsync(
        IReadOnlyList<DeviceMessageEnvelope> messages, CancellationToken cancellationToken = default)
    {
        if (messages.Count is < 1 or > 1_000)
            throw new DomainRuleException("telemetry.batch_size_invalid", "Ingestion batch must contain between 1 and 1,000 messages.");
        foreach (var message in messages) Validate(message);
        var prepared = unitOfWork is null ? await WriteAsync(messages, cancellationToken)
            : await unitOfWork.ExecuteAsync(token => WriteAsync(messages, token), cancellationToken);
        // Socket notifications are emitted only after the persistent transaction has committed.
        foreach (var item in prepared) await PublishRealtimeAsync(item, cancellationToken);
        return prepared.Select(item => item.Receipt).ToArray();
    }

    private async ValueTask<IReadOnlyList<PreparedIngestion>> WriteAsync(IReadOnlyList<DeviceMessageEnvelope> messages, CancellationToken ct)
    {
        var prepared = new List<PreparedIngestion>(messages.Count);
        var claimed = new List<(Guid Tenant, string Message)>();
        try
        {
            foreach (var message in messages)
                prepared.Add(await PrepareAsync(message, ct, () => claimed.Add((message.TenantId, message.MessageId))));
            var samples = prepared.SelectMany(item => item.Samples).ToArray();
            var events = prepared.SelectMany(item => item.Events).ToArray();
            for (var offset = 0; offset < samples.Length; offset += 100_000)
                await timeSeriesStore.WriteBatchAsync(samples.AsMemory(offset, Math.Min(100_000, samples.Length - offset)).ToArray(), ct);
            for (var offset = 0; offset < events.Length; offset += 10_000)
                await eventStore.WriteBatchAsync(events.AsMemory(offset, Math.Min(10_000, events.Length - offset)).ToArray(), ct);
            foreach (var item in prepared) await observer.OnAcceptedAsync(item.Message, item.Receipt, ct);
            return prepared;
        }
        catch
        {
            // The persistent adapter rolls back the entire transaction. Test-only/nontransactional stores
            // still release claimed identities with an independent token after caller cancellation.
            if (unitOfWork is null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                foreach (var (tenant, message) in claimed)
                    await deduplicationStore.ReleaseAsync(tenant, message, cleanup.Token);
            }
            throw;
        }
    }

    private async ValueTask<PreparedIngestion> PrepareAsync(DeviceMessageEnvelope message, CancellationToken cancellationToken, Action onClaimed)
    {
        Validate(message);
        var receivedAt = timeProvider.GetUtcNow();
        if (!await deduplicationStore.TryAcceptAsync(message.TenantId, message.MessageId, receivedAt.Add(message.Source == DeviceMessageSource.Driver ? DriverDeduplicationWindow : DeduplicationWindow), cancellationToken))
        {
            var duplicate = new IngestionReceipt(message.MessageId, Duplicate: true, AppliedToLatest: false, Late: false, receivedAt);
            return new PreparedIngestion(message, duplicate, [], []);
        }

        onClaimed();
        var applied = false;
        var late = false;
        var samples = new List<TelemetryPointSample>(message.Payload.Count);
        var events = new List<DeviceEvent>(message.Kind == DeviceMessageKind.Event ? 1 : 0);
        if (message.Kind == DeviceMessageKind.Event)
        {
            events.Add(new DeviceEvent(
                message.MessageId,
                message.TenantId,
                message.DeviceId,
                message.GatewayId,
                message.ProfileId,
                message.ProfileVersion,
                message.EventType!,
                JsonSerializer.SerializeToElement(message.Payload),
                message.ObservedAt,
                receivedAt,
                message.Sequence,
                message.Quality,
                message.Source,
                message.CorrelationId));
        }
        else foreach (var pair in message.Payload)
        {
            var metadata = message.MetadataFor(pair.Key);
            var latest = new LatestPointValue(
                message.TenantId,
                message.DeviceId,
                pair.Key,
                pair.Value.Clone(),
                metadata.ObservedAt,
                receivedAt,
                metadata.Sequence,
                metadata.Quality,
                message.Source,
                message.MessageId);
            var pointApplied = !message.Backfill && await latestStateStore.ApplyAsync(latest, cancellationToken);
            applied |= pointApplied;
            late |= !pointApplied;
            if (!metadata.SuppressHistory) samples.Add(new TelemetryPointSample(
                message.MessageId,
                message.TenantId,
                message.DeviceId,
                message.GatewayId,
                message.ProfileId,
                message.ProfileVersion,
                pair.Key,
                pair.Value.Clone(),
                metadata.ObservedAt,
                receivedAt,
                metadata.Sequence,
                metadata.Quality,
                message.Source,
                message.CorrelationId,
                !pointApplied));
        }

        if (message.Kind == DeviceMessageKind.State && !message.Backfill)
            await ApplyReportedShadowAsync(message, receivedAt, cancellationToken);
        return new PreparedIngestion(message, new IngestionReceipt(message.MessageId, Duplicate: false, applied, late, receivedAt), samples, events);
    }

    private async ValueTask PublishRealtimeAsync(PreparedIngestion prepared, CancellationToken cancellationToken)
    {
        var message = prepared.Message;
        var receipt = prepared.Receipt;
        if (receipt.Duplicate) return;
        var realtimeType = message.Kind == DeviceMessageKind.Event ? "device.event.received" : "telemetry.updated";
        await realtimePublisher.PublishAsync(new PlatformRealtimeEvent(
            message.TenantId,
            realtimeType,
            "device",
            message.DeviceId,
            message.CorrelationId,
            receipt.ReceivedAt,
            JsonSerializer.SerializeToElement(new
            {
                messageId = message.MessageId,
                deviceId = message.DeviceId,
                kind = message.Kind,
                eventType = message.EventType,
                observedAt = message.ObservedAt,
                sequence = message.Sequence,
                quality = message.Quality,
                payload = message.Payload,
                pointMetadata = message.PointMetadata,
                late = receipt.Late,
                backfill = message.Backfill
            })), cancellationToken);
    }

    private sealed record PreparedIngestion(
        DeviceMessageEnvelope Message,
        IngestionReceipt Receipt,
        IReadOnlyList<TelemetryPointSample> Samples,
        IReadOnlyList<DeviceEvent> Events);

    private async ValueTask ApplyReportedShadowAsync(DeviceMessageEnvelope message, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var current = await shadowStore.FindAsync(message.TenantId, message.DeviceId, cancellationToken)
            ?? new DeviceShadow(message.TenantId, message.DeviceId, new Dictionary<string, JsonElement>(), 0, new Dictionary<string, JsonElement>(), 0, now);
        var latest = (await latestStateStore.GetAsync(message.TenantId, message.DeviceId, cancellationToken)).ToDictionary(p => p.PointId);
        var accepted = message.Payload.Where(pair => latest.TryGetValue(pair.Key, out var point) && point.MessageId == message.MessageId
            && point.Quality is TelemetryQuality.Good or TelemetryQuality.Uncertain).ToArray();
        if (accepted.Length == 0) return;
        var reportedVersion = Math.Max(message.Sequence ?? 0, current.ReportedVersion + 1);
        var reported = new Dictionary<string, JsonElement>(current.Reported, StringComparer.Ordinal);
        foreach (var pair in accepted) reported[pair.Key] = pair.Value.Clone();
        await shadowStore.UpsertAsync(current with { Reported = reported, ReportedVersion = reportedVersion, UpdatedAt = now }, current.DesiredVersion, cancellationToken);
    }

    public void ValidateEnvelope(DeviceMessageEnvelope message) => Validate(message);

    private void Validate(DeviceMessageEnvelope message)
    {
        if (message.SchemaVersion != "1.0")
            throw new DomainRuleException("telemetry.schema_version_unsupported", "Only device message schema version 1.0 is supported.");
        if (message.TenantId == Guid.Empty || message.DeviceId == Guid.Empty || message.ProfileId == Guid.Empty)
            throw new DomainRuleException("telemetry.identifier_required", "Tenant, device and profile identifiers are required.");
        if (message.MessageId.Length is < 1 or > 200 || message.CorrelationId.Length is < 1 or > 200)
            throw new DomainRuleException("telemetry.message_identity_invalid", "MessageId and CorrelationId must contain 1 to 200 characters.");
        if (message.ProfileVersion < 1)
            throw new DomainRuleException("telemetry.profile_version_invalid", "Profile version must be positive.");
        if (message.Payload.Count > MaximumPointsPerMessage || message.Kind != DeviceMessageKind.Event && message.Payload.Count < 1)
            throw new DomainRuleException("telemetry.payload_size_invalid", $"Telemetry/state payloads require 1 to {MaximumPointsPerMessage} values; event payloads may be empty.");
        if (message.Kind == DeviceMessageKind.Event
            && (string.IsNullOrWhiteSpace(message.EventType) || message.EventType.Trim().Length > 200))
            throw new DomainRuleException("event.type_required", "Event messages require an eventType containing 1 to 200 characters.");
        if (message.ObservedAt > timeProvider.GetUtcNow().Add(MaximumFutureClockSkew))
            throw new DomainRuleException("telemetry.observed_at_in_future", "ObservedAt exceeds the allowed future clock skew.");
        if (message.PointMetadata is { } metadata)
        {
            if (metadata.Count > message.Payload.Count || metadata.Keys.Any(key => !message.Payload.ContainsKey(key))
                || metadata.Values.Any(value => !Enum.IsDefined(value.Quality) || value.ObservedAt > timeProvider.GetUtcNow().Add(MaximumFutureClockSkew)
                    || value.SuppressHistory && message.Source != DeviceMessageSource.Driver))
                throw new DomainRuleException("telemetry.point_metadata_invalid", "逐点采集时间、品质或历史策略无效。");
        }
        foreach (var pair in message.Payload)
        {
            if (pair.Key.Length is < 1 or > 200 || pair.Value.ValueKind == JsonValueKind.Undefined)
                throw new DomainRuleException("telemetry.payload_invalid", "Payload point identifiers and values are invalid.");
        }
    }
}

public sealed class DeviceShadowService(IDeviceShadowStore store, TimeProvider timeProvider)
{
    public async ValueTask<DeviceShadow> GetAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, deviceId, cancellationToken)
        ?? new DeviceShadow(tenantId, deviceId, new Dictionary<string, JsonElement>(), 0, new Dictionary<string, JsonElement>(), 0, timeProvider.GetUtcNow());

    public async ValueTask<DeviceShadow> SetDesiredAsync(
        Guid tenantId,
        Guid deviceId,
        long expectedVersion,
        IReadOnlyDictionary<string, JsonElement> values,
        CancellationToken cancellationToken = default)
    {
        if (values is null) throw new DomainRuleException("shadow.payload_invalid", "期望参数必须是对象。 ");
        if (values.Count > 10_000)
            throw new DomainRuleException("shadow.payload_too_large", "Desired shadow cannot exceed 10,000 values.");
        var current = await GetAsync(tenantId, deviceId, cancellationToken);
        if (current.DesiredVersion != expectedVersion)
            throw new DomainRuleException("shadow.version_conflict", "Shadow was modified by another request.");
        var desired = values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
        var updated = current with { Desired = desired, DesiredVersion = current.DesiredVersion + 1, UpdatedAt = timeProvider.GetUtcNow() };
        await store.UpsertAsync(updated, expectedVersion, cancellationToken);
        return updated;
    }
}

public sealed class BoundedIngestionPipeline
{
    private readonly Channel<IngestionWorkItem> _channel;
    private readonly int _batchSize;

    public BoundedIngestionPipeline(int capacity = 10_000, int batchSize = 500)
    {
        if (capacity < 1 || batchSize is < 1 or > 1_000 || batchSize > capacity)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity and batch size must be positive, with batch size <= min(capacity, 1000).");
        _batchSize = batchSize;
        _channel = Channel.CreateBounded<IngestionWorkItem>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    public ValueTask EnqueueAsync(DeviceMessageEnvelope message, CancellationToken cancellationToken = default)
        => _channel.Writer.WriteAsync(new IngestionWorkItem(message, null), cancellationToken);

    public async ValueTask SubmitAsync(DeviceMessageEnvelope message, CancellationToken cancellationToken = default)
        => await SubmitWithReceiptAsync(message, cancellationToken);

    public async ValueTask<IngestionReceipt?> SubmitWithReceiptAsync(DeviceMessageEnvelope message, CancellationToken cancellationToken = default, Action? onDequeued = null)
    {
        var completion = new TaskCompletionSource<IngestionReceipt?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.Writer.WriteAsync(new IngestionWorkItem(message, completion, onDequeued), cancellationToken);
        return await completion.Task.WaitAsync(cancellationToken);
    }

    public Task RunAsync(Func<IReadOnlyList<DeviceMessageEnvelope>, CancellationToken, ValueTask> handler, CancellationToken cancellationToken)
        => RunCoreAsync(async (messages, token) => { await handler(messages, token); return null; }, cancellationToken);

    public Task RunWithReceiptsAsync(Func<IReadOnlyList<DeviceMessageEnvelope>, CancellationToken,
        ValueTask<IReadOnlyList<IngestionReceipt>>> handler, CancellationToken cancellationToken)
        => RunCoreAsync(async (messages, token) => await handler(messages, token), cancellationToken);

    private async Task RunCoreAsync(Func<IReadOnlyList<DeviceMessageEnvelope>, CancellationToken,
        ValueTask<IReadOnlyList<IngestionReceipt>?>> handler, CancellationToken cancellationToken)
    {
        var work = new List<IngestionWorkItem>(_batchSize);
        while (await _channel.Reader.WaitToReadAsync(cancellationToken))
        {
            work.Clear();
            while (work.Count < _batchSize && _channel.Reader.TryRead(out var item)) work.Add(item);
            if (work.Count == 0) continue;
            foreach (var item in work) item.OnDequeued?.Invoke();
            try
            {
                var receipts = await handler(work.Select(item => item.Message).ToArray(), cancellationToken);
                if (receipts is not null && receipts.Count != work.Count)
                    throw new InvalidOperationException("Ingestion handler returned an incomplete receipt batch.");
                for (var i = 0; i < work.Count; i++) work[i].Completion?.TrySetResult(receipts?[i]);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                foreach (var item in work) item.Completion?.TrySetCanceled(cancellationToken);
                throw;
            }
            catch (DomainRuleException) when (work.Count > 1)
            {
                // A malformed message must not discard unrelated messages sharing its batch.
                foreach (var item in work)
                {
                    try
                    {
                        var receipts = await handler([item.Message], cancellationToken);
                        item.Completion?.TrySetResult(receipts?.Single());
                    }
                    catch (Exception exception) { item.Completion?.TrySetException(exception); }
                }
            }
            catch (Exception exception)
            {
                foreach (var item in work) item.Completion?.TrySetException(exception);
            }
        }
    }

    private sealed record IngestionWorkItem(DeviceMessageEnvelope Message, TaskCompletionSource<IngestionReceipt?>? Completion, Action? OnDequeued = null);
}
