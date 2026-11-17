using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class MaintenanceRolloutService(IPlatformDocumentStore store, MaintenanceService maintenance, IMaintenanceStore maintenanceStore,
    DeviceService devices, ProductProfileService profiles, ILatestDeviceStateStore latest, CommandService commands, ICommandStore commandStore,
    TenantAccessService access, BackgroundActorResolver actors, TimeProvider time)
{
    internal const string Kind = "maintenance-rollout";
    public async ValueTask<PlatformDocument> StartAsync(Guid tenantId, Guid taskId, RolloutPolicy policy, ActorPrincipal actor, HttpContext context, CancellationToken ct)
    {
        var task = await maintenance.GetRequiredTaskAsync(tenantId, taskId, ct);
        var existing = await store.FindAsync(tenantId, Kind, taskId, ct); if (existing is not null) return existing;
        if (task.Kind != MaintenanceTaskKind.Ota || task.Status != MaintenanceTaskStatus.Draft || string.IsNullOrWhiteSpace(policy.VersionPointId)
            || policy.WaveSize is < 1 or > 128 || policy.CanarySize < 0 || policy.CanarySize > policy.WaveSize
            || policy.StopAfterFailures < 1 || policy.FailurePercent is < 1 or > 100 || policy.CommandTimeoutSeconds is < 30 or > 3600 || policy.VerificationTimeoutSeconds is < 30 or > 86400 || policy.VerificationTimeoutSeconds < policy.CommandTimeoutSeconds)
            throw new DomainRuleException("maintenance.rollout_policy_invalid", "请选择固件版本点位和有效的灰度、失败停止及超时参数。");
        foreach (var id in task.DeviceIds)
        {
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.CommandsExecute, "device", id, ct);
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", id, ct);
            var (_, profile, definition) = await CommandEndpoints.ResolveAsync(tenantId, id, task.CommandType, devices, profiles, ct);
            CommandEndpoints.EnsureConfirmation(context, definition);
            if (!profile.Properties.Any(point => point.PointId == policy.VersionPointId && point.DataType == CapabilityDataType.String))
                throw new DomainRuleException("maintenance.version_point_invalid", "目标产品需包含设备真实上报的字符串固件版本属性。");
        }
        var firmware = await maintenance.GetRequiredFirmwareAsync(tenantId, task.FirmwarePackageId!.Value, ct);
        var data = new MaintenanceRollout(taskId, task.Name, firmware.Id, firmware.Version, actor.SubjectId, policy, task.DeviceIds.Select(id => new RolloutTarget(id)).ToArray(), time.GetUtcNow(), CanaryCompleted: policy.CanarySize == 0);
        var row = new PlatformDocument(taskId, tenantId, Kind, task.Name, "Pending", time.GetUtcNow(), DocumentData.Write(data), 1, time.GetUtcNow(), taskId);
        if (!await store.TrySaveAsync(row, 0, ct)) return (await store.FindAsync(tenantId, Kind, taskId, ct))!;
        // The durable plan is committed first; replay never creates a second command key.
        await maintenanceStore.UpdateTaskAsync(task with { Status = MaintenanceTaskStatus.Submitted, SubmittedAt = time.GetUtcNow(), Revision = task.Revision + 1 }, task.Revision, ct);
        return row;
    }

    public async ValueTask ProcessDueAsync(CancellationToken ct)
    {
        foreach (var candidate in (await store.QueryAsync(null, Kind, new(1, 20, DueBefore: time.GetUtcNow()), ct)).Items)
        {
            var row = candidate with { DueAt = time.GetUtcNow().AddMinutes(1), Revision = candidate.Revision + 1, UpdatedAt = time.GetUtcNow() };
            if (!await store.TrySaveAsync(row, candidate.Revision, ct)) continue;
            var data = row.Read<MaintenanceRollout>(); var targets = data.Targets.ToArray(); var actor = actors.Resolve(data.OwnerSubject); var state = row.State;
            try
            {
                await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.CommandsExecute, "maintenance-task", data.TaskId, ct);
                var task = await maintenance.GetRequiredTaskAsync(row.TenantId, data.TaskId, ct);
                if (task.Status == MaintenanceTaskStatus.Draft)
                    await maintenanceStore.UpdateTaskAsync(task with { Status = MaintenanceTaskStatus.Submitted, SubmittedAt = data.StartedAt, Revision = task.Revision + 1 }, task.Revision, ct);
                var cancelling = state == "Cancelling" || task.Status == MaintenanceTaskStatus.CancellationRequested;
                for (var index = 0; index < targets.Length; index++)
                {
                    var target = targets[index];
                    if (cancelling && target.Status == "Pending") { targets[index] = target with { Status = "Cancelled", Detail = "尚未下发，已取消。" }; continue; }
                    if (target.Status == "Preparing" && target.CommandId is { } preparingId)
                    {
                        var prepared = await commandStore.FindAsync(row.TenantId, preparingId, ct);
                        if (prepared is not null) target = targets[index] = target with { Status = "Submitted", StartedAt = prepared.CreatedAt, VerificationDeadline = prepared.CreatedAt.AddSeconds(data.Policy.VerificationTimeoutSeconds) };
                        else if (cancelling) { targets[index] = target with { Status = "Cancelled", Detail = "尚未下发，已取消。" }; continue; }
                    }
                    if (target.CommandId is not { } commandId || target.Status is not ("Submitted" or "Verifying")) continue;
                    await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.TelemetryRead, "device", target.DeviceId, ct);
                    if (cancelling) { try { await commands.CancelAsync(row.TenantId, commandId, ct); } catch (DomainRuleException error) when (error.ErrorCode == "command.cancel_too_late") { } }
                    var command = await commands.GetRequiredAsync(row.TenantId, commandId, ct);
                    var version = (await latest.GetAsync(row.TenantId, target.DeviceId, ct)).FirstOrDefault(point => point.PointId == data.Policy.VersionPointId);
                    var actual = version?.Value.ValueKind == System.Text.Json.JsonValueKind.String ? version.Value.GetString() : null;
                    if (version is not null && version.Quality == TelemetryQuality.Good && version.ObservedAt >= command.CreatedAt && version.ObservedAt <= time.GetUtcNow().AddSeconds(60) && actual == data.ExpectedVersion)
                        targets[index] = target with { Status = "Confirmed", ActualVersion = actual, Detail = "已收到设备新上报的目标固件版本。" };
                    else if (command.IsTerminal && command.Status != DeviceCommandStatus.Succeeded)
                        targets[index] = target with { Status = command.Status == DeviceCommandStatus.Cancelled ? "Cancelled" : "Failed", ActualVersion = actual, Detail = command.ResultMessage ?? command.Status.ToString() };
                    else if (time.GetUtcNow() >= target.VerificationDeadline)
                        targets[index] = target with { Status = "TimedOut", ActualVersion = actual, Detail = "未在时限内收到目标固件版本，不能认定升级成功。" };
                    else targets[index] = target with { Status = command.Status == DeviceCommandStatus.Succeeded ? "Verifying" : "Submitted", ActualVersion = actual, Detail = command.Status == DeviceCommandStatus.Succeeded ? "命令已完成，等待设备重新上报版本。" : "等待设备执行回执。" };
                }
                var active = targets.Any(target => target.Status is "Submitted" or "Verifying"); var failed = targets.Count(target => target.Status is "Failed" or "TimedOut");
                var finished = targets.Count(target => target.Status is "Confirmed" or "AlreadyCurrent" or "Failed" or "TimedOut");
                var failureStop = failed - data.FailureBaseline >= data.Policy.StopAfterFailures || failed > data.FailureBaseline && (failed - data.FailureBaseline) * 100d / Math.Max(1, finished - data.FailureBaseline) >= data.Policy.FailurePercent;
                if (!active && cancelling) { state = "Cancelled"; data = data with { Reason = "已停止后续批次，已发出的命令保留实际结果。" }; }
                else if (failureStop && targets.Any(target => target.Status is "Pending" or "Preparing")) { state = active ? "Stopping" : "Paused"; data = data with { Reason = "已达到失败停止阈值，未开始的设备保持待执行。" }; }
                else if (!active && !targets.Any(target => target.Status is "Pending" or "Preparing")) { state = failed > 0 ? "CompletedWithFailures" : "Succeeded"; data = data with { Reason = null }; }
                else if (!active && !data.CanaryCompleted && targets.Any(target => target.Status is "Confirmed" or "AlreadyCurrent" or "Failed" or "TimedOut"))
                { data = data with { CanaryCompleted = true }; state = data.Policy.PauseAfterCanary ? "Paused" : "Running"; data = data with { Reason = data.Policy.PauseAfterCanary ? "首批设备处理完成，请核对实际版本后继续。" : null }; }
                else if (!active && state is not ("Paused" or "Stopping") && !cancelling)
                {
                    var count = !data.CanaryCompleted && data.Policy.CanarySize > 0 ? data.Policy.CanarySize : data.Policy.WaveSize;
                    foreach (var index in Enumerable.Range(0, targets.Length).Where(index => targets[index].Status is "Pending" or "Preparing").Take(count))
                    {
                        var target = targets[index]; await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.CommandsExecute, "device", target.DeviceId, ct);
                        await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.TelemetryRead, "device", target.DeviceId, ct);
                        var (device, profile, definition) = await CommandEndpoints.ResolveAsync(row.TenantId, target.DeviceId, task.CommandType, devices, profiles, ct);
                        var version = (await latest.GetAsync(row.TenantId, target.DeviceId, ct)).FirstOrDefault(point => point.PointId == data.Policy.VersionPointId);
                        if (version is not null && version.Quality == TelemetryQuality.Good && version.Value.ValueKind == System.Text.Json.JsonValueKind.String && version.Value.GetString() == data.ExpectedVersion
                            && version.ObservedAt >= time.GetUtcNow().AddMinutes(-5) && version.ObservedAt <= time.GetUtcNow().AddSeconds(60))
                        { targets[index] = target with { Status = "AlreadyCurrent", ActualVersion = data.ExpectedVersion, Detail = "设备近期已上报目标版本，本次未发送升级命令。" }; continue; }
                        var commandKey = $"rollout:{row.Id}:{device.Id}:{target.Attempt}";
                        targets[index] = target = target with { Status = "Preparing", CommandId = CommandService.SubmissionId(row.TenantId, commandKey) };
                        var reservation = row with { Data = DocumentData.Write(data with { Targets = targets.ToArray() }), Revision = row.Revision + 1, DueAt = time.GetUtcNow().AddMinutes(1), UpdatedAt = time.GetUtcNow() };
                        if (!await store.TrySaveAsync(reservation, row.Revision, ct)) throw new DomainRuleException("maintenance.rollout_conflict", "计划正在被其他操作更新。");
                        row = reservation;
                        if ((await store.FindAsync(row.TenantId, Kind, row.Id, ct))?.Revision != row.Revision) break;
                        var command = (await commands.SubmitAsync(new(row.TenantId, device.Id, profile.Id, definition, task.Parameters,
                            commandKey, $"rollout:{row.Id}", time.GetUtcNow().AddMilliseconds(Math.Min(data.Policy.CommandTimeoutSeconds * 1000, definition.TimeoutMilliseconds))), ct)).Command;
                        targets[index] = target with { Status = "Submitted", CommandId = command.Id, StartedAt = command.CreatedAt, VerificationDeadline = command.CreatedAt.AddSeconds(data.Policy.VerificationTimeoutSeconds), Detail = "已进入控制队列。" };
                        data = data with { Targets = targets.ToArray() }; var checkpoint = row with { Data = DocumentData.Write(data), Revision = row.Revision + 1, DueAt = time.GetUtcNow().AddMinutes(1), UpdatedAt = time.GetUtcNow() };
                        if (!await store.TrySaveAsync(checkpoint, row.Revision, ct)) throw new DomainRuleException("maintenance.rollout_conflict", "计划正在被其他操作更新。");
                        row = checkpoint;
                    }
                    state = "Running";
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is DomainRuleException or AccessDeniedException or ResourceNotFoundException)
            { state = "Paused"; data = data with { Reason = error.Message }; }
            data = data with { Targets = targets.ToArray() };
            await store.TrySaveAsync(row with
            {
                State = state,
                DueAt = state is "Pending" or "Running" or "Stopping" or "Cancelling" ? time.GetUtcNow().AddSeconds(3) : null,
                Data = DocumentData.Write(data),
                Revision = row.Revision + 1,
                UpdatedAt = time.GetUtcNow()
            }, row.Revision, ct);
        }
    }
}
