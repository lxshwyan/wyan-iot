using System.Text.Json;
using System.Security.Cryptography;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Products;

namespace IoTPlatform.DeviceGateway;

// Each point owns its next read time and failure backoff. A batch only contains due points.
public sealed class DriverPointSchedule(IReadOnlyList<PointDefinition> definitions)
{
    private readonly Dictionary<string, (DateTimeOffset Due, int Failures)> _points = definitions
        .Where(p => p.SamplingMode == SamplingMode.Poll).ToDictionary(p => p.PointId, _ => (DateTimeOffset.MinValue, 0));
    private readonly Dictionary<string, int> _intervals = definitions.Where(p => p.SamplingMode == SamplingMode.Poll)
        .ToDictionary(p => p.PointId, p => Math.Max(100, p.SamplingIntervalMilliseconds ?? 5_000));
    public bool HasDue(DateTimeOffset now) => _points.Values.Any(p => p.Due <= now);
    public IReadOnlyList<DriverPoint> Due(IReadOnlyList<DriverPoint> points, DateTimeOffset now) =>
        points.Where(p => _points.TryGetValue(p.PointId, out var next) && next.Due <= now).ToArray();
    public void Complete(IReadOnlyList<DriverPoint> requested, IReadOnlyList<DriverValue> values, bool succeeded, DateTimeOffset now)
    {
        var healthy = values.Where(v => v.Quality is DriverDataQuality.Good or DriverDataQuality.Uncertain).Select(v => v.PointId).ToHashSet();
        foreach (var point in requested)
        {
            var failures = succeeded && healthy.Contains(point.PointId) ? 0 : Math.Min(6, _points[point.PointId].Failures + 1);
            var interval = _intervals[point.PointId];
            var delay = failures == 0 ? interval : Math.Max(interval, Math.Min(60_000L, (long)interval * (1 << failures)));
            _points[point.PointId] = (now.AddMilliseconds(delay), failures);
        }
    }
}

// Deadband and quality policies affect history only. Latest values, quality changes,
// rule evaluation and connection liveness still receive every actual observation.
public sealed class DriverSamplePolicy
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(Guid Device, string Point), (JsonElement Value, DevicePointMetadata Metadata)> _history = [];
    public IReadOnlyDictionary<string, DevicePointMetadata> Prepare(Guid deviceId, ProductProfile profile,
        IReadOnlyList<DriverValue> values, IReadOnlyDictionary<string, JsonElement> payload)
    {
        lock (_gate)
        {
            var definitions = profile.Properties.ToDictionary(p => p.PointId);
            return values.GroupBy(v => v.PointId).ToDictionary(g => g.Key, g =>
            {
                var value = g.Last(); var quality = MapQuality(value.Quality);
                var suppress = false;
                if (definitions.TryGetValue(g.Key, out var point))
                {
                    suppress = point.QualityPolicy == "good-only" && quality != TelemetryQuality.Good
                        || point.QualityPolicy == "good-or-uncertain" && quality is TelemetryQuality.Bad or TelemetryQuality.Offline;
                    if (!suppress && point.Deadband is > 0 && quality == TelemetryQuality.Good
                        && _history.TryGetValue((deviceId, g.Key), out var last) && last.Metadata.Quality == quality
                        && value.ObservedAt >= last.Metadata.ObservedAt
                        && value.ObservedAt - last.Metadata.ObservedAt < TimeSpan.FromMilliseconds(Math.Max(60_000L, (long)(point.SamplingIntervalMilliseconds ?? 5_000) * 10))
                        && payload[g.Key].TryGetDouble(out var numeric) && last.Value.TryGetDouble(out var previous))
                        suppress = Math.Abs(numeric - previous) < point.Deadband.Value;
                }
                return new DevicePointMetadata(value.ObservedAt, quality, value.Sequence, suppress);
            });
        }
    }
    public void Commit(Guid deviceId, IReadOnlyDictionary<string, JsonElement> payload, IReadOnlyDictionary<string, DevicePointMetadata> metadata)
    {
        lock (_gate)
            foreach (var pair in metadata.Where(p => !p.Value.SuppressHistory))
                _history[(deviceId, pair.Key)] = (payload[pair.Key].Clone(), pair.Value);
    }
    public static string Fingerprint(Guid profileId, IReadOnlyDictionary<string, JsonElement> payload,
        IReadOnlyDictionary<string, DevicePointMetadata>? metadata, string? sourceMessageId = null)
    {
        // Derived storage policy must not change message identity on a device retry.
        var identity = new
        {
            profileId,
            sourceMessageId,
            payload = payload.OrderBy(p => p.Key).Select(p => new { point = p.Key, value = p.Value }),
            points = metadata?.OrderBy(p => p.Key).Select(p => new { point = p.Key, p.Value.ObservedAt, p.Value.Quality, p.Value.Sequence })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity)))[..32];
    }
    public static TelemetryQuality MapQuality(DriverDataQuality quality) => quality switch
    { DriverDataQuality.Good => TelemetryQuality.Good, DriverDataQuality.Uncertain => TelemetryQuality.Uncertain, DriverDataQuality.NotConnected => TelemetryQuality.Offline, _ => TelemetryQuality.Bad };
}
