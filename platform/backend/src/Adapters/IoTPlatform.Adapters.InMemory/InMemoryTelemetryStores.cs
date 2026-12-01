using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Telemetry;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryMessageDeduplicationStore(TimeProvider timeProvider) : IMessageDeduplicationStore
{
    private readonly ConcurrentDictionary<(Guid TenantId, string MessageId), DateTimeOffset> _messages = new();
    private long _operations;

    public ValueTask<bool> TryAcceptAsync(Guid tenantId, string messageId, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _operations) % 1_000 == 0)
        {
            var now = timeProvider.GetUtcNow();
            foreach (var expired in _messages.Where(pair => pair.Value <= now).Select(pair => pair.Key))
                _messages.TryRemove(expired, out _);
        }
        return ValueTask.FromResult(_messages.TryAdd((tenantId, messageId), expiresAt));
    }

    public ValueTask<int> DeleteExpiredAsync(DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var keys = _messages.Where(pair => pair.Value <= now).Take(Math.Clamp(batchSize, 1, 100_000)).Select(pair => pair.Key).ToArray();
        var removed = keys.Count(key => _messages.TryRemove(key, out _));
        return ValueTask.FromResult(removed);
    }

    public ValueTask ReleaseAsync(Guid tenantId, string messageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _messages.TryRemove((tenantId, messageId), out _);
        return ValueTask.CompletedTask;
    }
}

public sealed class InMemoryLatestDeviceStateStore : ILatestDeviceStateStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid TenantId, Guid DeviceId, string PointId), LatestPointValue> _values = new();

    public ValueTask<bool> ApplyAsync(LatestPointValue value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var key = (value.TenantId, value.DeviceId, value.PointId);
            if (_values.TryGetValue(key, out var current) && !IsNewer(value, current))
                return ValueTask.FromResult(false);
            _values[key] = value with { Value = value.Value.Clone() };
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<IReadOnlyList<LatestPointValue>> GetAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<LatestPointValue>>(_values.Values
                .Where(value => value.TenantId == tenantId && value.DeviceId == deviceId)
                .OrderBy(value => value.PointId, StringComparer.Ordinal)
                .Select(value => value with { Value = value.Value.Clone() })
                .ToArray());
        }
    }

    public ValueTask<IReadOnlySet<Guid>> GetReportedDevicesAsync(Guid tenantId, IReadOnlySet<Guid> deviceIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_lock)
            return ValueTask.FromResult<IReadOnlySet<Guid>>(_values.Values.Where(value => value.TenantId == tenantId
                && deviceIds.Contains(value.DeviceId) && value.Source != DeviceMessageSource.Calculation)
                .Select(value => value.DeviceId).ToHashSet());
    }

    private static bool IsNewer(LatestPointValue candidate, LatestPointValue current)
    {
        if (candidate.Sequence is { } candidateSequence && current.Sequence is { } currentSequence)
            return candidateSequence > currentSequence;
        var observedComparison = candidate.ObservedAt.CompareTo(current.ObservedAt);
        return observedComparison > 0 || observedComparison == 0 && candidate.ReceivedAt > current.ReceivedAt;
    }
}

public sealed class InMemoryDeviceShadowStore : IDeviceShadowStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid TenantId, Guid DeviceId), DeviceShadow> _shadows = new();

    public ValueTask<DeviceShadow?> FindAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_shadows.TryGetValue((tenantId, deviceId), out var shadow) ? Clone(shadow) : null);
        }
    }

    public ValueTask UpsertAsync(DeviceShadow shadow, long expectedDesiredVersion, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_shadows.TryGetValue((shadow.TenantId, shadow.DeviceId), out var current) && current.DesiredVersion != expectedDesiredVersion)
                throw new DomainRuleException("shadow.version_conflict", "Shadow was modified by another request.");
            if (!_shadows.ContainsKey((shadow.TenantId, shadow.DeviceId)) && expectedDesiredVersion != 0)
                throw new DomainRuleException("shadow.version_conflict", "Shadow was modified by another request.");
            if (current is not null)
            {
                if (shadow.DesiredVersion > expectedDesiredVersion)
                    shadow = shadow with { Reported = current.Reported, ReportedVersion = current.ReportedVersion };
                else
                {
                    var reported = new Dictionary<string, JsonElement>(current.Reported, StringComparer.Ordinal);
                    if (shadow.ReportedVersion >= current.ReportedVersion)
                        foreach (var pair in shadow.Reported) reported[pair.Key] = pair.Value;
                    shadow = shadow with { Desired = current.Desired, Reported = reported, ReportedVersion = Math.Max(shadow.ReportedVersion, current.ReportedVersion) };
                }
            }
            _shadows[(shadow.TenantId, shadow.DeviceId)] = Clone(shadow);
        }
        return ValueTask.CompletedTask;
    }

    private static DeviceShadow Clone(DeviceShadow shadow) => shadow with
    {
        Desired = shadow.Desired.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal),
        Reported = shadow.Reported.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal)
    };
}

public sealed class InMemoryTelemetryTimeSeriesStore : ITelemetryTimeSeriesStore
{
    private readonly Lock _lock = new();
    private readonly List<TelemetryPointSample> _samples = [];

    public ValueTask WriteBatchAsync(IReadOnlyList<TelemetryPointSample> samples, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _samples.AddRange(samples.Select(Clone));
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<TelemetryHistoryPage> QueryAsync(TelemetryHistoryQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateQuery(query);
        var offset = DecodeCursor(query.Cursor);
        lock (_lock)
        {
            var matching = _samples
                .Where(sample => sample.TenantId == query.TenantId
                    && sample.DeviceId == query.DeviceId
                    && (query.ProfileId is null || sample.ProfileId == query.ProfileId)
                    && (query.PointId is null || sample.PointId == query.PointId)
                    && sample.ObservedAt >= query.From
                    && sample.ObservedAt < query.To)
                .OrderBy(sample => sample.ObservedAt)
                .ThenBy(sample => sample.MessageId, StringComparer.Ordinal)
                .ThenBy(sample => sample.PointId, StringComparer.Ordinal)
                .Skip(offset)
                .Take(query.Limit + 1)
                .Select(Clone)
                .ToArray();
            var hasMore = matching.Length > query.Limit;
            var items = matching.Take(query.Limit).ToArray();
            var next = hasMore ? EncodeCursor(offset + items.Length) : null;
            return ValueTask.FromResult(new TelemetryHistoryPage(items, next, hasMore));
        }
    }

    public ValueTask<IReadOnlyList<TelemetryAggregate>> AggregateAsync(TelemetryHistoryQuery query, TimeSpan bucket, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateQuery(query);
        if (bucket < TimeSpan.FromSeconds(1) || bucket > TimeSpan.FromDays(365))
            throw new DomainRuleException("telemetry.bucket_invalid", "Aggregation bucket must be between one second and 365 days.");
        lock (_lock)
        {
            var ticks = bucket.Ticks;
            var result = _samples
                .Where(sample => sample.TenantId == query.TenantId
                    && sample.DeviceId == query.DeviceId
                    && (query.ProfileId is null || sample.ProfileId == query.ProfileId)
                    && (query.PointId is null || sample.PointId == query.PointId)
                    && sample.ObservedAt >= query.From
                    && sample.ObservedAt < query.To)
                .GroupBy(sample => new DateTimeOffset(sample.ObservedAt.UtcTicks / ticks * ticks, TimeSpan.Zero))
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    var numbers = group.Select(sample => TryNumber(sample.Value)).Where(value => value.HasValue).Select(value => value!.Value).ToArray();
                    var quality = group.Any(sample => sample.Quality is not BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Good)
                        ? BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Uncertain
                        : BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Good;
                    return new TelemetryAggregate(
                        group.Key,
                        group.Count(),
                        numbers.Length == 0 ? null : numbers.Min(),
                        numbers.Length == 0 ? null : numbers.Max(),
                        numbers.Length == 0 ? null : numbers.Average(),
                        numbers.Length == 0 ? null : numbers.Sum(),
                        quality);
                })
                .Take(query.Limit)
                .ToArray();
            return ValueTask.FromResult<IReadOnlyList<TelemetryAggregate>>(result);
        }
    }

    public ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (batchSize is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        lock (_lock)
        {
            var targets = _samples.Where(sample => sample.TenantId == tenantId && sample.ObservedAt < cutoff).Take(batchSize).ToArray();
            foreach (var target in targets)
                _samples.Remove(target);
            return ValueTask.FromResult(targets.Length);
        }
    }

    private static void ValidateQuery(TelemetryHistoryQuery query)
    {
        if (query.TenantId == Guid.Empty || query.DeviceId == Guid.Empty || query.From >= query.To)
            throw new DomainRuleException("telemetry.query_invalid", "Tenant, device and a valid time range are required.");
        if (query.Limit is < 1 or > 10_000)
            throw new DomainRuleException("telemetry.query_limit_invalid", "Limit must be between 1 and 10,000.");
    }

    private static double? TryNumber(JsonElement element) => element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var number) ? number : null;
    private static TelemetryPointSample Clone(TelemetryPointSample sample) => sample with { Value = sample.Value.Clone() };
    private static string EncodeCursor(int offset) => Convert.ToBase64String(Encoding.UTF8.GetBytes(offset.ToString(CultureInfo.InvariantCulture)));
    private static int DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return 0;
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            return int.TryParse(text, CultureInfo.InvariantCulture, out var offset) && offset >= 0 ? offset : throw new FormatException();
        }
        catch (FormatException)
        {
            throw new DomainRuleException("pagination.cursor_invalid", "Cursor is invalid.");
        }
    }
}

public sealed class InMemoryDeviceEventStore : IDeviceEventStore
{
    private readonly Lock _lock = new();
    private readonly List<DeviceEvent> _events = [];

    public ValueTask WriteBatchAsync(IReadOnlyList<DeviceEvent> events, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _events.AddRange(events.Select(Clone));
        return ValueTask.CompletedTask;
    }

    public ValueTask<DeviceEventPage> QueryAsync(DeviceEventQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(query);
        var offset = DecodeCursor(query.Cursor);
        lock (_lock)
        {
            var matching = _events
                .Where(item => item.TenantId == query.TenantId
                    && item.DeviceId == query.DeviceId
                    && (query.EventType is null || item.EventType == query.EventType)
                    && item.ObservedAt >= query.From
                    && item.ObservedAt < query.To)
                .OrderByDescending(item => item.ObservedAt)
                .ThenBy(item => item.MessageId, StringComparer.Ordinal)
                .Skip(offset)
                .Take(query.Limit + 1)
                .Select(Clone)
                .ToArray();
            var hasMore = matching.Length > query.Limit;
            var items = matching.Take(query.Limit).ToArray();
            return ValueTask.FromResult(new DeviceEventPage(items, hasMore ? EncodeCursor(offset + items.Length) : null, hasMore));
        }
    }

    public ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (batchSize is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        lock (_lock)
        {
            var targets = _events.Where(item => item.TenantId == tenantId && item.ObservedAt < cutoff).Take(batchSize).ToArray();
            foreach (var target in targets) _events.Remove(target);
            return ValueTask.FromResult(targets.Length);
        }
    }

    private static void Validate(DeviceEventQuery query)
    {
        if (query.TenantId == Guid.Empty || query.DeviceId == Guid.Empty || query.From >= query.To || query.Limit is < 1 or > 10_000)
            throw new DomainRuleException("event.query_invalid", "Device event query is invalid.");
    }

    private static DeviceEvent Clone(DeviceEvent item) => item with { Payload = item.Payload.Clone() };
    private static string EncodeCursor(int offset) => Convert.ToBase64String(Encoding.UTF8.GetBytes(offset.ToString(CultureInfo.InvariantCulture)));
    private static int DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return 0;
        try
        {
            var value = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            return int.TryParse(value, CultureInfo.InvariantCulture, out var offset) && offset >= 0 ? offset : throw new FormatException();
        }
        catch (FormatException)
        {
            throw new DomainRuleException("pagination.cursor_invalid", "Cursor is invalid.");
        }
    }
}
