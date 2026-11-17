using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Rules;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class RuleTests
{
    [Fact]
    public async Task Rule_engine_is_deterministic_rate_limited_recovers_and_supports_version_rollback()
    {
        var time = new MutableTimeProvider(new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.Zero));
        var rules = new InMemoryRuleStore();
        var states = new InMemoryRuleEvaluationStateStore();
        var alarms = new InMemoryAlarmStore();
        var linkage = new RecordingRuleCommandSink();
        var service = new RuleService(rules, time);
        var tenantId = Guid.NewGuid();
        var sourceDeviceId = Guid.NewGuid();
        var targetDeviceId = Guid.NewGuid();
        var draft = await service.CreateAsync(
            tenantId, "High temperature", "temperature.high", AlarmSeverity.Critical,
            RuleCondition.Create(sourceDeviceId, "temperature", RuleComparison.GreaterThan, 30, 2),
            cooldownSeconds: 1, maximumTriggersPerHour: 1,
            RuleLinkage.Create(targetDeviceId, "door.open", EmptyObject(), 3));
        var published = await service.PublishAsync(tenantId, draft.Id);
        var engine = new RuleEngine(rules, states, alarms, linkage, time, new NullPlatformRealtimePublisher(), new NullAlarmLifecycleObserver());

        await engine.EvaluateAsync(Message(tenantId, Guid.NewGuid(), "other-device-1", 99));
        await engine.EvaluateAsync(Message(tenantId, Guid.NewGuid(), "other-device-2", 99));
        Assert.Empty(await alarms.ListAsync(tenantId, null, 10));

        await engine.EvaluateAsync(Message(tenantId, sourceDeviceId, "corr-1", 31));
        Assert.Empty(await alarms.ListAsync(tenantId, null, 10));
        await engine.EvaluateAsync(Message(tenantId, sourceDeviceId, "corr-2", 32));
        var alarm = Assert.Single(await alarms.ListAsync(tenantId, null, 10));
        Assert.Equal(AlarmStatus.Active, alarm.Status);
        Assert.Single(linkage.Requests);

        time.Advance(TimeSpan.FromSeconds(2));
        await engine.EvaluateAsync(Message(tenantId, sourceDeviceId, "corr-3", 33));
        Assert.Equal(1, Assert.Single(await alarms.ListAsync(tenantId, null, 10)).OccurrenceCount);
        Assert.Single(linkage.Requests);

        await engine.EvaluateAsync(Message(tenantId, sourceDeviceId, "corr-4", 20));
        Assert.Equal(AlarmStatus.Recovered, Assert.Single(await alarms.ListAsync(tenantId, null, 10)).Status);

        var rollback = await service.RollbackAsync(tenantId, published.Id);
        Assert.Equal(2, rollback.Version);
        Assert.Equal(RuleStatus.Published, rollback.Status);
        Assert.Equal(RuleStatus.Deprecated, (await rules.FindAsync(tenantId, published.Id))?.Status);
    }

    [Fact]
    public async Task Bad_unrelated_point_does_not_block_a_healthy_point_rule_and_stale_mixed_conditions_do_not_fire()
    {
        var time = new MutableTimeProvider(DateTimeOffset.UtcNow); var rules = new InMemoryRuleStore(); var states = new InMemoryRuleEvaluationStateStore();
        var alarms = new InMemoryAlarmStore(); var service = new RuleService(rules, time); var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        var draft = await service.CreateAsync(tenant, "Healthy point", "healthy.high", AlarmSeverity.Warning,
            RuleCondition.Create(device, "temperature", RuleComparison.GreaterThan, 30, 1), 1, 100, null);
        await service.PublishAsync(tenant, draft.Id);
        var engine = new RuleEngine(rules, states, alarms, new RecordingRuleCommandSink(), time, new NullPlatformRealtimePublisher(), new NullAlarmLifecycleObserver());
        var message = Message(tenant, device, "mixed-quality", 40) with
        {
            Quality = TelemetryQuality.Bad,
            Payload = new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(40), ["broken"] = JsonSerializer.SerializeToElement(0) },
            PointMetadata = new Dictionary<string, DevicePointMetadata> { ["temperature"] = new(time.GetUtcNow(), TelemetryQuality.Good), ["broken"] = new(time.GetUtcNow().AddSeconds(-30), TelemetryQuality.Bad) }
        };
        await engine.EvaluateAsync(message);
        Assert.Equal(AlarmStatus.Active, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
        // A bad value cannot recover the healthy point's alarm.
        await engine.EvaluateAsync(message with { MessageId = "bad-next", CorrelationId = "bad-next", Payload = new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(10) }, PointMetadata = null });
        Assert.Equal(AlarmStatus.Active, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
    }

    private static DeviceMessageEnvelope Message(Guid tenantId, Guid deviceId, string correlationId, double value) => new(
        "1.0", correlationId, tenantId, deviceId, null, Guid.NewGuid(), 1,
        DeviceMessageKind.Telemetry, DeviceMessageSource.Simulator, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        null, TelemetryQuality.Good, correlationId,
        new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(value) });

    private static JsonElement EmptyObject() => JsonDocument.Parse("{}").RootElement.Clone();

    private sealed class RecordingRuleCommandSink : IRuleCommandSink
    {
        public List<RuleCommandRequest> Requests { get; } = [];
        public ValueTask<Guid?> SubmitAsync(RuleCommandRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return ValueTask.FromResult<Guid?>(Guid.NewGuid());
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset value) : TimeProvider
    {
        private DateTimeOffset _value = value;
        public override DateTimeOffset GetUtcNow() => _value;
        public void Advance(TimeSpan duration) => _value += duration;
    }
}
