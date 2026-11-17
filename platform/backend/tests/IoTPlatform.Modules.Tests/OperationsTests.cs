using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Operations;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class OperationsTests
{
    [Fact]
    public async Task Alarm_escalation_delivers_to_each_stage_and_work_order_requires_complete_transition_path()
    {
        var now = new DateTimeOffset(2026, 10, 18, 8, 0, 0, TimeSpan.Zero);
        var time = new MutableTimeProvider(now);
        var store = new InMemoryOperationsStore();
        var service = new OperationsService(store, new SystemIdGenerator(), time);
        var tenantId = Guid.NewGuid();
        var first = await service.CreateResponderGroupAsync(tenantId, "一线值班", ["operator-a"]);
        var second = await service.CreateResponderGroupAsync(tenantId, "平台主管", ["manager-b"]);
        var policy = await service.CreatePolicyAsync(
            tenantId,
            "严重告警五分钟升级",
            OperationsSeverity.Warning,
            [EscalationStage.Create(1, first.Id, 0), EscalationStage.Create(2, second.Id, 5)],
            autoCreateWorkOrder: true);
        var alarmId = Guid.NewGuid();
        var snapshot = new AlarmOperationalSnapshot(
            tenantId, alarmId, Guid.NewGuid(), OperationsSeverity.Critical,
            "temperature.high", "机柜温度 42°C", "alarm-correlation", now, now,
            AlarmLifecycleState.Active, null);

        await service.ObserveAlarmAsync(snapshot);

        var incident = Assert.Single(await service.ListIncidentsAsync(tenantId, 10));
        Assert.Equal(policy.Id, incident.PolicyId);
        Assert.Equal(1, incident.CurrentStage);
        Assert.Equal(now.AddMinutes(5), incident.NextEscalationAt);
        Assert.Single(await service.ListNotificationsAsync(tenantId, "operator-a", 10));
        var workOrder = Assert.Single(await service.ListWorkOrdersAsync(tenantId, null, 10));
        Assert.Equal("operator-a", workOrder.AssignedTo);
        Assert.Equal(WorkOrderPriority.Urgent, workOrder.Priority);

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, await service.ProcessDueEscalationsAsync(10));
        Assert.Single(await service.ListNotificationsAsync(tenantId, "manager-b", 10));
        incident = Assert.Single(await service.ListIncidentsAsync(tenantId, 10));
        Assert.Equal(IncidentStatus.Exhausted, incident.Status);
        Assert.Equal(2, incident.CurrentStage);

        workOrder = await service.TransitionWorkOrderAsync(tenantId, workOrder.Id, "accept", "operator-a", null);
        workOrder = await service.TransitionWorkOrderAsync(tenantId, workOrder.Id, "start", "operator-a", null);
        workOrder = await service.TransitionWorkOrderAsync(tenantId, workOrder.Id, "request-verification", "operator-a", "温控恢复并连续观察 15 分钟");
        Assert.Equal(WorkOrderStatus.PendingVerification, workOrder.Status);
        workOrder = await service.TransitionWorkOrderAsync(tenantId, workOrder.Id, "verify", "manager-b", "复核通过");
        Assert.Equal(WorkOrderStatus.Closed, workOrder.Status);
        Assert.Equal(5, (await service.ListWorkOrderActivitiesAsync(tenantId, workOrder.Id)).Count);

        await service.ObserveAlarmAsync(snapshot with { State = AlarmLifecycleState.Acknowledged, Actor = "operator-a" });
        Assert.Equal(IncidentStatus.Acknowledged, Assert.Single(await service.ListIncidentsAsync(tenantId, 10)).Status);
    }

    [Fact]
    public void Escalation_policy_rejects_non_increasing_delays_and_duplicate_groups()
    {
        var tenantId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        Assert.Throws<DomainRuleException>(() => AlarmEscalationPolicy.Create(
            Guid.NewGuid(), tenantId, "无效策略", OperationsSeverity.Info,
            [EscalationStage.Create(1, groupId, 0), EscalationStage.Create(2, groupId, 0)],
            false, DateTimeOffset.UtcNow));
    }

    private sealed class MutableTimeProvider(DateTimeOffset value) : TimeProvider
    {
        private DateTimeOffset _value = value;
        public override DateTimeOffset GetUtcNow() => _value;
        public void Advance(TimeSpan duration) => _value += duration;
    }
}
