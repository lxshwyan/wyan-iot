using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class ConsoleWorkflowTests
{
    [Fact]
    public async Task Device_search_finds_records_beyond_the_first_two_hundred_and_is_tenant_scoped()
    {
        var store = new InMemoryDeviceStore();
        var tenant = Guid.NewGuid();
        var profile = Guid.NewGuid();
        for (var index = 1; index <= 250; index++)
            await store.AddAsync(Device.Create(Guid.NewGuid(), tenant, profile, null, $"环境监测 {index:000}", $"env-{index:000}", DateTimeOffset.UtcNow));
        var result = await store.SearchAsync(tenant, new DeviceListFilter(Search: "ENV-250"), 1, 10);
        Assert.Equal(1, result.Total);
        Assert.Equal("env-250", Assert.Single(result.Items).ExternalId);
        Assert.Equal(10, (await store.SearchAsync(tenant, new DeviceListFilter(), 25, 10)).Items.Count);
        Assert.Equal(0, (await store.SearchAsync(Guid.NewGuid(), new DeviceListFilter(), 1, 10)).Total);
        Assert.Empty((await store.SearchAsync(tenant, new DeviceListFilter(DeviceIds: new HashSet<Guid>()), 1, 10)).Items);
    }

    [Fact]
    public async Task Effective_permissions_keep_explicit_denials_and_read_only_roles()
    {
        var store = new InMemoryTenantAccessStore();
        var tenant = Tenant.Create(Guid.NewGuid(), "权限验收", DateTimeOffset.UtcNow);
        await store.AddTenantAsync(tenant);
        await store.UpsertMembershipAsync(TenantMembership.Create(tenant.Id, "viewer", TenantRole.Viewer, DateTimeOffset.UtcNow));
        await store.AddGrantAsync(ResourceGrant.Create(Guid.NewGuid(), tenant.Id, "viewer", "device", null, PlatformActions.DevicesRead, GrantEffect.Deny, DateTimeOffset.UtcNow));
        var access = new TenantAccessService(store);
        var capabilities = await access.GetCapabilitiesAsync(new ActorPrincipal("viewer", null), tenant.Id);
        Assert.DoesNotContain(capabilities, item => item.Action == PlatformActions.DevicesRead && item.ResourceType == "device");
        Assert.DoesNotContain(capabilities, item => item.Action == PlatformActions.AccessManage);
        Assert.Contains(capabilities, item => item.Action == PlatformActions.TelemetryRead);
        await Assert.ThrowsAsync<AccessDeniedException>(async () => await access.GetCapabilitiesAsync(new ActorPrincipal("outsider", null), tenant.Id));
    }

    [Fact]
    public async Task Rules_require_duration_and_combined_values_and_use_recovery_hysteresis()
    {
        var time = new TestTime();
        var rules = new InMemoryRuleStore();
        var states = new InMemoryRuleEvaluationStateStore();
        var alarms = new InMemoryAlarmStore();
        var service = new RuleService(rules, time);
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        var condition = RuleCondition.Create(device, "temperature", RuleComparison.GreaterThan, 30, 2, durationSeconds: 10,
            recoveryThreshold: 28, additionalConditions: [new RulePredicate("humidity", RuleComparison.GreaterThan, 60)]);
        var draft = await service.CreateAsync(tenant, "组合温湿度", "environment.high", AlarmSeverity.Warning, condition, 0, 100, null);
        await service.PublishAsync(tenant, draft.Id);
        var engine = new RuleEngine(rules, states, alarms, new NullRuleCommandSink(), time, new NullPlatformRealtimePublisher(), new NullAlarmLifecycleObserver());
        await engine.EvaluateAsync(Message(tenant, device, time, 31, 65));
        time.Advance(5); await engine.EvaluateAsync(Message(tenant, device, time, 31, 65));
        Assert.Empty(await alarms.ListAsync(tenant, null, 10));
        time.Advance(5); await engine.EvaluateAsync(Message(tenant, device, time, 31, 65));
        Assert.Equal(AlarmStatus.Active, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
        time.Advance(1); await engine.EvaluateAsync(Message(tenant, device, time, 29, 65));
        Assert.Equal(AlarmStatus.Active, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
        time.Advance(1); await engine.EvaluateAsync(Message(tenant, device, time, 27, 65));
        Assert.Equal(AlarmStatus.Recovered, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
    }

    [Fact]
    public async Task Invalid_samples_and_large_gaps_interrupt_pending_duration()
    {
        var time = new TestTime();
        var rules = new InMemoryRuleStore(); var states = new InMemoryRuleEvaluationStateStore(); var alarms = new InMemoryAlarmStore();
        var service = new RuleService(rules, time); var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        var condition = RuleCondition.Create(device, "temperature", RuleComparison.GreaterThan, 30, 1, durationSeconds: 10, maximumSampleGapSeconds: 20);
        var rule = await service.CreateAsync(tenant, "连续高温", "temperature.high", AlarmSeverity.Warning, condition, 0, 100, null);
        await service.PublishAsync(tenant, rule.Id);
        var engine = new RuleEngine(rules, states, alarms, new NullRuleCommandSink(), time, new NullPlatformRealtimePublisher(), new NullAlarmLifecycleObserver());
        await engine.EvaluateAsync(Message(tenant, device, time, 31, 60));
        time.Advance(5); await engine.EvaluateAsync(Message(tenant, device, time, 31, 60) with { Quality = TelemetryQuality.Bad });
        time.Advance(6); await engine.EvaluateAsync(Message(tenant, device, time, 31, 60));
        Assert.Empty(await alarms.ListAsync(tenant, null, 10));
        time.Advance(30); await engine.EvaluateAsync(Message(tenant, device, time, 31, 60));
        Assert.Empty(await alarms.ListAsync(tenant, null, 10));
        time.Advance(10); await engine.EvaluateAsync(Message(tenant, device, time, 31, 60));
        Assert.Equal(AlarmStatus.Active, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
        time.Advance(1); await engine.EvaluateAsync(Message(tenant, device, time, 0, 60) with { Quality = TelemetryQuality.Bad });
        Assert.Equal(AlarmStatus.Active, Assert.Single(await alarms.ListAsync(tenant, null, 10)).Status);
    }

    [Fact]
    public void Any_conditions_fail_closed_on_missing_values_and_validate_recovery_direction()
    {
        var condition = RuleCondition.Create(Guid.NewGuid(), "temperature", RuleComparison.GreaterThan, 30, 1,
            additionalConditions: [new RulePredicate("humidity", RuleComparison.GreaterThan, 60)], matchMode: RuleMatchMode.Any);
        Assert.Null(condition.Evaluate(new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(31) }));
        Assert.True(condition.Evaluate(new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(20), ["humidity"] = JsonSerializer.SerializeToElement(65) })?.Matches);
        Assert.Throws<DomainRuleException>(() => RuleCondition.Create(Guid.NewGuid(), "temperature", RuleComparison.GreaterThan, 30, 1, recoveryThreshold: 35));
    }

    private static DeviceMessageEnvelope Message(Guid tenant, Guid device, TimeProvider time, double temperature, double humidity)
    {
        var id = Guid.NewGuid().ToString();
        return new DeviceMessageEnvelope("1.0", id, tenant, device, null, Guid.NewGuid(), 1,
            DeviceMessageKind.Telemetry, DeviceMessageSource.Simulator, time.GetUtcNow(), time.GetUtcNow(), null,
            TelemetryQuality.Good, id, new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(temperature), ["humidity"] = JsonSerializer.SerializeToElement(humidity) });
    }

    private sealed class TestTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int seconds) => _now += TimeSpan.FromSeconds(seconds);
    }
}
