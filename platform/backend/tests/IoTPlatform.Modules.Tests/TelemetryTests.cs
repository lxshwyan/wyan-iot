using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Mqtt;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.BuildingBlocks.Application;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class TelemetryTests
{
    [Fact]
    public async Task Backfill_preserves_history_without_changing_current_state_and_deduplicates_for_the_entire_edge_retention()
    {
        var time = new TestTimeProvider(DateTimeOffset.UtcNow);
        var latest = new InMemoryLatestDeviceStateStore(); var shadows = new InMemoryDeviceShadowStore();
        var series = new InMemoryTelemetryTimeSeriesStore();
        var service = new TelemetryIngestionService(new InMemoryMessageDeduplicationStore(time), latest, shadows, series,
            new InMemoryDeviceEventStore(), time, new NullPlatformRealtimePublisher(), new NullTelemetryMessageObserver());
        var message = Message("edge-backfill", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 99,
            time.GetUtcNow(), DeviceMessageKind.State) with
        { Source = DeviceMessageSource.Driver, Backfill = true };
        var receipt = await service.IngestAsync(message);
        Assert.False(receipt.AppliedToLatest); Assert.True(receipt.Late);
        Assert.Empty(await latest.GetAsync(message.TenantId, message.DeviceId));
        Assert.Null(await shadows.FindAsync(message.TenantId, message.DeviceId));
        var history = await series.QueryAsync(new(message.TenantId, message.DeviceId, "temperature", time.GetUtcNow().AddHours(-1), time.GetUtcNow().AddHours(1), 10));
        Assert.Equal(99, Assert.Single(history.Items).Value.GetDouble());
        time.Advance(TimeSpan.FromDays(7));
        Assert.True((await service.IngestAsync(message)).Duplicate);
    }

    [Fact]
    public async Task An_invalid_message_in_a_batch_does_not_drop_other_messages_or_mark_them_as_duplicates()
    {
        var time = new TestTimeProvider(DateTimeOffset.UtcNow);
        var latest = new InMemoryLatestDeviceStateStore();
        var service = new TelemetryIngestionService(new InMemoryMessageDeduplicationStore(time), latest,
            new InMemoryDeviceShadowStore(), new InMemoryTelemetryTimeSeriesStore(), new InMemoryDeviceEventStore(),
            time, new NullPlatformRealtimePublisher(), new NullTelemetryMessageObserver());
        var valid = Message("valid-batch", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 12.5, time.GetUtcNow(), DeviceMessageKind.Telemetry);
        var invalid = valid with { MessageId = "future-batch", ObservedAt = time.GetUtcNow().AddHours(1) };
        var queue = new BoundedIngestionPipeline(10, 10);
        var accepted = queue.SubmitWithReceiptAsync(valid).AsTask();
        var rejected = queue.SubmitWithReceiptAsync(invalid).AsTask();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var worker = queue.RunWithReceiptsAsync(service.IngestBatchAsync, stop.Token);
        Assert.False((await accepted)!.Duplicate);
        await Assert.ThrowsAsync<DomainRuleException>(async () => await rejected);
        Assert.Equal(12.5, Assert.Single(await latest.GetAsync(valid.TenantId, valid.DeviceId)).Value.GetDouble());
        await stop.CancelAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
    }

    [Fact]
    public async Task Ingestion_deduplicates_preserves_late_history_and_updates_shadow()
    {
        var time = new TestTimeProvider(new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.Zero));
        var dedup = new InMemoryMessageDeduplicationStore(time);
        var latest = new InMemoryLatestDeviceStateStore();
        var shadows = new InMemoryDeviceShadowStore();
        var series = new InMemoryTelemetryTimeSeriesStore();
        var service = new TelemetryIngestionService(dedup, latest, shadows, series, new InMemoryDeviceEventStore(), time, new NullPlatformRealtimePublisher(), new NullTelemetryMessageObserver());
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var profileId = Guid.NewGuid();

        var first = Message("message-2", tenantId, deviceId, profileId, sequence: 2, value: 22.2, time.GetUtcNow(), DeviceMessageKind.State);
        var accepted = await service.IngestAsync(first);
        var duplicate = await service.IngestAsync(first);
        var late = await service.IngestAsync(Message("message-1", tenantId, deviceId, profileId, 1, 18.5, time.GetUtcNow().AddMinutes(-1), DeviceMessageKind.Telemetry));

        Assert.True(accepted.AppliedToLatest);
        Assert.True(duplicate.Duplicate);
        Assert.True(late.Late);
        var current = Assert.Single(await latest.GetAsync(tenantId, deviceId));
        Assert.Equal(22.2, current.Value.GetDouble());

        var history = await series.QueryAsync(new TelemetryHistoryQuery(tenantId, deviceId, "temperature", time.GetUtcNow().AddHours(-1), time.GetUtcNow().AddHours(1), 10));
        Assert.Equal(2, history.Items.Count);
        Assert.Contains(history.Items, sample => sample.Late);

        var shadow = await shadows.FindAsync(tenantId, deviceId);
        Assert.NotNull(shadow);
        Assert.Equal(2, shadow.ReportedVersion);
        Assert.Equal(22.2, shadow.Reported["temperature"].GetDouble());
    }

    [Fact]
    public void Mqtt_decoder_requires_topic_identity_to_match_payload()
    {
        var decoder = new JsonMqttEnvelopeDecoder();
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var request = new IngestDeviceMessageRequest(
            "1.0", "mqtt-1", tenantId, deviceId, null, Guid.NewGuid(), 1,
            "Telemetry", "Device", DateTimeOffset.UtcNow, 1, "Good", null,
            new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(20) });
        var payload = JsonSerializer.SerializeToUtf8Bytes(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var envelope = decoder.Decode($"iot/v1/{tenantId}/{deviceId}/messages", payload, DateTimeOffset.UtcNow);
        Assert.Equal(deviceId, envelope.DeviceId);

        var error = Assert.Throws<DomainRuleException>(() =>
            decoder.Decode($"iot/v1/{tenantId}/{Guid.NewGuid()}/messages", payload, DateTimeOffset.UtcNow));
        Assert.Equal("mqtt.topic_identity_mismatch", error.ErrorCode);
    }

    [Fact]
    public async Task Batch_uses_one_time_series_write_and_failed_write_can_be_retried()
    {
        var time = new TestTimeProvider(DateTimeOffset.UtcNow);
        var series = new FailOnceTimeSeriesStore();
        var service = new TelemetryIngestionService(
            new InMemoryMessageDeduplicationStore(time), new InMemoryLatestDeviceStateStore(),
            new InMemoryDeviceShadowStore(), series, new InMemoryDeviceEventStore(), time,
            new NullPlatformRealtimePublisher(), new NullTelemetryMessageObserver());
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var first = Message("batch-1", tenantId, Guid.NewGuid(), profileId, 1, 1, time.GetUtcNow(), DeviceMessageKind.Telemetry);
        var second = Message("batch-2", tenantId, Guid.NewGuid(), profileId, 1, 2, time.GetUtcNow(), DeviceMessageKind.Telemetry);

        await Assert.ThrowsAsync<IOException>(async () => await service.IngestBatchAsync([first, second]));
        var retried = await service.IngestBatchAsync([first, second]);

        Assert.All(retried, receipt => Assert.False(receipt.Duplicate));
        Assert.Equal(2, series.WriteAttempts);
        Assert.Equal(2, series.LastBatchSize);
    }

    [Fact]
    public async Task Device_event_is_durable_queryable_and_does_not_pollute_point_state()
    {
        var now = new DateTimeOffset(2026, 10, 9, 8, 30, 0, TimeSpan.Zero);
        var time = new TestTimeProvider(now);
        var latest = new InMemoryLatestDeviceStateStore();
        var series = new InMemoryTelemetryTimeSeriesStore();
        var events = new InMemoryDeviceEventStore();
        var service = new TelemetryIngestionService(
            new InMemoryMessageDeduplicationStore(time), latest, new InMemoryDeviceShadowStore(),
            series, events, time, new NullPlatformRealtimePublisher(), new NullTelemetryMessageObserver());
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var message = new DeviceMessageEnvelope(
            "1.0", "event-1", tenantId, deviceId, null, profileId, 3,
            DeviceMessageKind.Event, DeviceMessageSource.Device, now, now, 42,
            TelemetryQuality.Good, "event-1",
            new Dictionary<string, JsonElement>
            {
                ["zone"] = JsonSerializer.SerializeToElement(7),
                ["alarm"] = JsonSerializer.SerializeToElement(true)
            },
            "alarm.raised");

        var accepted = await service.IngestAsync(message);
        var duplicate = await service.IngestAsync(message);
        var page = await events.QueryAsync(new DeviceEventQuery(
            tenantId, deviceId, "alarm.raised", now.AddMinutes(-1), now.AddMinutes(1), 20));

        Assert.False(accepted.Duplicate);
        Assert.True(duplicate.Duplicate);
        var stored = Assert.Single(page.Items);
        Assert.Equal(7, stored.Payload.GetProperty("zone").GetInt32());
        Assert.True(stored.Payload.GetProperty("alarm").GetBoolean());
        Assert.Empty(await latest.GetAsync(tenantId, deviceId));
        var history = await series.QueryAsync(new TelemetryHistoryQuery(
            tenantId, deviceId, null, now.AddMinutes(-1), now.AddMinutes(1), 20));
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task Bounded_pipeline_applies_backpressure_until_reader_advances()
    {
        var pipeline = new BoundedIngestionPipeline(capacity: 1, batchSize: 1);
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        await pipeline.EnqueueAsync(Message("queue-1", tenantId, Guid.NewGuid(), profileId, 1, 1, DateTimeOffset.UtcNow, DeviceMessageKind.Telemetry));
        var blocked = pipeline.EnqueueAsync(Message("queue-2", tenantId, Guid.NewGuid(), profileId, 1, 2, DateTimeOffset.UtcNow, DeviceMessageKind.Telemetry)).AsTask();
        Assert.False(blocked.IsCompleted);

        using var cancellation = new CancellationTokenSource();
        var processed = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = pipeline.RunAsync((batch, _) =>
        {
            if (Interlocked.Add(ref processed, batch.Count) == 2) completed.TrySetResult();
            return ValueTask.CompletedTask;
        }, cancellation.Token);
        await blocked;
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner);
    }

    [Fact]
    public async Task Reliable_pipeline_submission_waits_for_storage_and_propagates_failure()
    {
        var pipeline = new BoundedIngestionPipeline(capacity: 2, batchSize: 1);
        var message = Message(
            "reliable-1", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 1,
            DateTimeOffset.UtcNow, DeviceMessageKind.Telemetry);
        using var cancellation = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = pipeline.RunAsync(async (_, _) =>
        {
            await release.Task;
            throw new IOException("storage unavailable");
        }, cancellation.Token);

        var submitted = pipeline.SubmitAsync(message).AsTask();
        await Task.Delay(20);
        Assert.False(submitted.IsCompleted);
        release.SetResult();
        var error = await Assert.ThrowsAsync<IOException>(() => submitted);
        Assert.Equal("storage unavailable", error.Message);

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner);
    }

    private static DeviceMessageEnvelope Message(
        string messageId,
        Guid tenantId,
        Guid deviceId,
        Guid profileId,
        long sequence,
        double value,
        DateTimeOffset observedAt,
        DeviceMessageKind kind) => new(
            "1.0", messageId, tenantId, deviceId, null, profileId, 1, kind, DeviceMessageSource.Simulator,
            observedAt, observedAt, sequence, TelemetryQuality.Good, messageId,
            new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(value) });

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan value) => now += value;
    }

    private sealed class FailOnceTimeSeriesStore : ITelemetryTimeSeriesStore
    {
        private bool _fail = true;
        public int WriteAttempts { get; private set; }
        public int LastBatchSize { get; private set; }
        public ValueTask WriteBatchAsync(IReadOnlyList<TelemetryPointSample> samples, CancellationToken cancellationToken = default)
        {
            WriteAttempts++;
            if (_fail) { _fail = false; throw new IOException("injected downstream outage"); }
            LastBatchSize = samples.Count;
            return ValueTask.CompletedTask;
        }
        public ValueTask<TelemetryHistoryPage> QueryAsync(TelemetryHistoryQuery query, CancellationToken cancellationToken = default) => ValueTask.FromResult(new TelemetryHistoryPage([], null, false));
        public ValueTask<IReadOnlyList<TelemetryAggregate>> AggregateAsync(TelemetryHistoryQuery query, TimeSpan bucket, CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<TelemetryAggregate>>([]);
        public ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    }
}
