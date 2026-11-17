using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class PointSamplingTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddMinutes(-5);
    private static PointDefinition Point(string id, int interval = 1000, double? band = null, string policy = "accept") =>
        PointDefinition.Create(id, id, CapabilityDataType.Decimal, PointAccessMode.Read, samplingMode: SamplingMode.Poll,
            samplingIntervalMilliseconds: interval, deadband: band, qualityPolicy: policy);
    private static DriverPoint DriverPoint(string id) => new(id, id, "Decimal", 0);
    private static DriverValue Value(string id, double value, DateTimeOffset at, DriverDataQuality quality = DriverDataQuality.Good) => new(id, JsonSerializer.SerializeToElement(value), at, quality);
    private static ProductProfile Profile(params PointDefinition[] points) => ProductProfile.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        "Sampling", "Test", "Test", 1, "core.modbus-tcp", "1.x", "{}", "{}", points, [], [], null, "1.x", Start);

    [Fact]
    public void One_second_and_one_minute_points_are_only_read_on_their_own_schedule()
    {
        var schedule = new DriverPointSchedule([Point("fast"), Point("slow", 60_000)]);
        DriverPoint[] points = [DriverPoint("fast"), DriverPoint("slow")];
        var reads = new Dictionary<string, int> { ["fast"] = 0, ["slow"] = 0 };
        for (var second = 0; second <= 60; second++)
        {
            var now = Start.AddSeconds(second); var due = schedule.Due(points, now);
            foreach (var point in due) reads[point.PointId]++;
            schedule.Complete(due, due.Select(p => Value(p.PointId, second, now)).ToArray(), true, now);
        }
        Assert.Equal(61, reads["fast"]); Assert.Equal(2, reads["slow"]);
    }

    [Fact]
    public void Failing_point_backs_off_without_delaying_the_healthy_point()
    {
        var schedule = new DriverPointSchedule([Point("healthy"), Point("broken")]);
        DriverPoint[] points = [DriverPoint("healthy"), DriverPoint("broken")];
        schedule.Complete(points, [Value("healthy", 1, Start), Value("broken", 0, Start, DriverDataQuality.Bad)], true, Start);
        Assert.Equal("healthy", Assert.Single(schedule.Due(points, Start.AddSeconds(1))).PointId);
        Assert.Equal(2, schedule.Due(points, Start.AddSeconds(2)).Count);
        schedule.Complete([points[1]], [], false, Start.AddSeconds(2));
        Assert.DoesNotContain(schedule.Due(points, Start.AddSeconds(5)), p => p.PointId == "broken");
        Assert.Contains(schedule.Due(points, Start.AddSeconds(6)), p => p.PointId == "broken");
    }

    [Fact]
    public void History_deadband_uses_last_saved_engineering_value_and_keeps_quality_changes_and_heartbeat()
    {
        var profile = Profile(Point("temperature", band: 1)); var policy = new DriverSamplePolicy(); var id = Guid.NewGuid();
        IReadOnlyDictionary<string, DevicePointMetadata> Sample(double number, int seconds, DriverDataQuality quality = DriverDataQuality.Good)
        {
            var payload = new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(number) };
            var metadata = policy.Prepare(id, profile, [Value("temperature", number, Start.AddSeconds(seconds), quality)], payload);
            policy.Commit(id, payload, metadata); return metadata;
        }
        Assert.False(Sample(20, 0)["temperature"].SuppressHistory);
        Assert.True(Sample(20.4, 1)["temperature"].SuppressHistory);
        Assert.False(Sample(21, 2)["temperature"].SuppressHistory);
        Assert.False(Sample(21, 3, DriverDataQuality.Bad)["temperature"].SuppressHistory);
        Assert.False(Sample(21, 4)["temperature"].SuppressHistory);
        Assert.False(Sample(21, 64)["temperature"].SuppressHistory);
    }

    [Fact]
    public void Retrying_an_observation_keeps_identity_when_deadband_policy_changes_but_distinct_events_keep_distinct_ids()
    {
        var profile = Profile(Point("value", band: 1)); var policy = new DriverSamplePolicy(); var device = Guid.NewGuid();
        var payload = new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(23) };
        var values = new[] { Value("value", 23, Start) };
        var first = policy.Prepare(device, profile, values, payload); policy.Commit(device, payload, first);
        var retry = policy.Prepare(device, profile, values, payload); Assert.True(retry["value"].SuppressHistory);
        Assert.Equal(DriverSamplePolicy.Fingerprint(profile.Id, payload, first), DriverSamplePolicy.Fingerprint(profile.Id, payload, retry));
        Assert.NotEqual(DriverSamplePolicy.Fingerprint(profile.Id, payload, first, "event-one"), DriverSamplePolicy.Fingerprint(profile.Id, payload, first, "event-two"));
    }

    [Theory]
    [InlineData("accept", false)]
    [InlineData("good-only", true)]
    [InlineData("good-or-uncertain", false)]
    public void History_quality_policies_are_executable_and_unknown_policies_are_rejected(string policy, bool suppressed)
    {
        var result = new DriverSamplePolicy().Prepare(Guid.NewGuid(), Profile(Point("value", policy: policy)),
            [Value("value", 1, Start, DriverDataQuality.Uncertain)], new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(1) });
        Assert.Equal(suppressed, result["value"].SuppressHistory);
        Assert.Equal(TelemetryQuality.Uncertain, result["value"].Quality);
        Assert.Throws<DomainRuleException>(() => Point("invalid", policy: "pretend"));
    }

    [Fact]
    public async Task Mixed_point_quality_time_and_history_policy_survive_ingestion_and_latest_state()
    {
        var latest = new InMemoryLatestDeviceStateStore(); var history = new InMemoryTelemetryTimeSeriesStore();
        var service = new TelemetryIngestionService(new InMemoryMessageDeduplicationStore(TimeProvider.System), latest, new InMemoryDeviceShadowStore(), history,
            new InMemoryDeviceEventStore(), TimeProvider.System, new NullPlatformRealtimePublisher(), new NullTelemetryMessageObserver());
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid(); var profile = Guid.NewGuid();
        var payload = new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(23), ["pressure"] = JsonSerializer.SerializeToElement(0) };
        var message = new DeviceMessageEnvelope("1.0", "mixed-001", tenant, device, null, profile, 1, DeviceMessageKind.Telemetry, DeviceMessageSource.Driver,
            Start.AddSeconds(5), Start.AddSeconds(6), null, TelemetryQuality.Bad, "mixed", payload)
        { PointMetadata = new Dictionary<string, DevicePointMetadata> { ["temperature"] = new(Start, TelemetryQuality.Good), ["pressure"] = new(Start.AddSeconds(5), TelemetryQuality.Bad) } };
        await service.IngestAsync(message);
        var values = await latest.GetAsync(tenant, device);
        Assert.Equal(TelemetryQuality.Good, values.Single(p => p.PointId == "temperature").Quality);
        Assert.Equal(Start, values.Single(p => p.PointId == "temperature").ObservedAt);
        var query = new TelemetryHistoryQuery(tenant, device, null, Start.AddSeconds(-1), Start.AddMinutes(1), 100);
        var samples = (await history.QueryAsync(query)).Items;
        Assert.Equal(2, samples.Count);
        Assert.Equal(TelemetryQuality.Bad, samples.Single(p => p.PointId == "pressure").Quality);
        Assert.Equal(Start.AddSeconds(5), samples.Single(p => p.PointId == "pressure").ObservedAt);
        var next = message with
        {
            MessageId = "mixed-002",
            PointMetadata = new Dictionary<string, DevicePointMetadata>
            {
                ["temperature"] = new(Start.AddSeconds(10), TelemetryQuality.Good, SuppressHistory: true),
                ["pressure"] = new(Start.AddSeconds(10), TelemetryQuality.Good)
            }
        };
        await service.IngestAsync(next);
        Assert.Equal(Start.AddSeconds(10), (await latest.GetAsync(tenant, device)).Single(p => p.PointId == "temperature").ObservedAt);
        Assert.Equal(3, (await history.QueryAsync(query)).Items.Count);
        var duplicate = await service.IngestAsync(next); Assert.True(duplicate.Duplicate);
        Assert.Equal(3, (await history.QueryAsync(query)).Items.Count);
    }
}
