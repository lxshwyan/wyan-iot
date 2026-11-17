using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class SceneService(IPlatformDocumentStore store, DeviceService devices, ProductProfileService products,
    ILatestDeviceStateStore latest, CommandService commands, TenantAccessService access, BackgroundActorResolver actors,
    NotificationService notifications, IAlarmStore alarms, IAlarmLifecycleObserver alarmObserver,
    IPlatformRealtimePublisher realtime, TimeProvider time, PositionHistoryService positions)
{
    internal const string Scenes = "automation-scene";
    internal const string Executions = "scene-execution";

    public async ValueTask<PlatformDocument> SaveAsync(Guid tenantId, Guid id, SceneDefinition definition, bool enabled,
        long expectedRevision, ActorPrincipal actor, CancellationToken ct)
    {
        definition = definition.Validate();
        await ValidateResourcesAsync(tenantId, definition, actor, enabled, ct);
        var existing = await store.FindAsync(tenantId, Scenes, id, ct);
        if ((existing?.Revision ?? 0) != expectedRevision) throw Conflict();
        var old = existing?.Read<SceneState>();
        if (old?.Pending is not null) throw new DomainRuleException("scene.queue_busy", "场景正在记录本次执行，请稍后保存。");
        var now = time.GetUtcNow();
        var next = definition.Trigger == "Schedule" ? SceneClock.Next(definition.Schedule!, now.AddTicks(-1), now) : (DateTimeOffset?)null;
        if (enabled && definition.Trigger == "Schedule" && next is null) throw new DomainRuleException("scene.schedule_elapsed", "执行时间已经过去，请选择未来时间。");
        var state = new SceneState(definition, actor.SubjectId, enabled, old?.CreatedAt ?? now, next, old?.LastTriggeredAt);
        var row = new PlatformDocument(id, tenantId, Scenes, definition.Name, enabled ? "Enabled" : "Disabled",
            enabled && definition.Trigger != "Manual" ? next ?? now : null, DocumentData.Write(state), expectedRevision + 1, now);
        if (!await store.TrySaveAsync(row, expectedRevision, ct)) throw Conflict();
        return row;
    }

    internal async ValueTask ValidateResourcesAsync(Guid tenantId, SceneDefinition definition, ActorPrincipal actor, bool enabled, CancellationToken ct)
    {
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.RulesManage, Scenes, cancellationToken: ct);
        foreach (var condition in definition.Conditions)
        {
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", condition.DeviceId, ct);
            var device = await devices.GetRequiredAsync(tenantId, condition.DeviceId, ct);
            if (condition.Kind == "Geofence")
            {
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "geofence", condition.GeofenceId, ct);
                _ = await store.FindAsync(tenantId, PositionHistoryService.Fences, condition.GeofenceId!.Value, ct)
                    ?? throw new ResourceNotFoundException("geofence.not_found", "围栏不存在，请重新选择。");
            }
            if (condition.Kind != "Offline") await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", condition.DeviceId, ct);
            if (condition.Kind == "Property" || !string.IsNullOrWhiteSpace(condition.PointId))
            {
                var profile = await products.GetRequiredAsync(tenantId, device.ProductProfileId, ct);
                if (!profile.Properties.Any(p => p.PointId == condition.PointId && (condition.Kind != "Property" || p.DataType is CapabilityDataType.Decimal or CapabilityDataType.Integer)))
                    throw new DomainRuleException("scene.point_invalid", "条件点位必须来自所选设备的物模型。");
            }
        }
        foreach (var action in definition.Actions)
        {
            if (action.Kind == "Notification")
            {
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, action.ChannelId, ct);
                var channel = (await store.FindAsync(tenantId, NotificationService.Channels, action.ChannelId!.Value, ct))?.Read<NotificationChannel>()
                    ?? throw new ResourceNotFoundException("scene.channel_not_found", "请选择当前组织的通知渠道。");
                if (enabled && !channel.Enabled) throw new DomainRuleException("scene.channel_disabled", "通知渠道已停用。");
                continue;
            }
            var device = await devices.GetRequiredAsync(tenantId, action.DeviceId!.Value, ct);
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", device.Id, ct);
            if (action.Kind == "Alarm")
            {
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.AlarmsManage, "alarm", cancellationToken: ct);
                continue;
            }
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.CommandsExecute, "device", device.Id, ct);
            if (enabled && device.LifecycleStatus != DeviceLifecycleStatus.Active) throw new DomainRuleException("scene.device_inactive", "启用场景前请先激活动作设备。");
            var product = await products.GetRequiredAsync(tenantId, device.ProductProfileId, ct);
            var function = product.Functions.FirstOrDefault(f => f.FunctionId == action.FunctionId)
                ?? throw new DomainRuleException("scene.function_invalid", "请选择设备物模型中的功能。");
            ProfileSchemaValidator.EnsureValidInstance(function.InputSchema, action.Parameters!.Value.GetRawText(), "scene.parameters_invalid");
            if (function.RiskLevel is CommandRiskLevel.High or CommandRiskLevel.Critical && !action.AllowHighRisk)
                throw new DomainRuleException("scene.risk_confirmation_required", "高风险动作需要明确允许自动执行。");
        }
    }

    public async ValueTask<IReadOnlyList<SceneConditionEvidence>> EvaluateAsync(Guid tenantId, SceneDefinition definition,
        ActorPrincipal actor, CancellationToken ct)
    {
        var result = new List<SceneConditionEvidence>(); var now = time.GetUtcNow();
        foreach (var condition in definition.Conditions)
        {
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", condition.DeviceId, ct);
            var device = await devices.GetRequiredAsync(tenantId, condition.DeviceId, ct);
            if (device.LifecycleStatus != DeviceLifecycleStatus.Active) { result.Add(new(null, "设备未激活或已停用。", null)); continue; }
            var maxAge = TimeSpan.FromSeconds(condition.MaximumAgeSeconds);
            if (condition.Kind == "Geofence")
            {
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "geofence", condition.GeofenceId, ct);
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", device.Id, ct);
                var fence = await store.FindAsync(tenantId, PositionHistoryService.Fences, condition.GeofenceId!.Value, ct);
                var fix = await positions.ResolveAsync(tenantId, device.Id, condition.MaximumAgeSeconds, ct);
                if (fence is null || !fence.Read<Geofence>().Enabled || fix is null) { result.Add(new(null, "围栏已停用或位置缺失、过期。", fix?.ObservedAt)); continue; }
                var distance = fence.Read<Geofence>().DistanceMeters(fix.Longitude, fix.Latitude); var inside = distance <= fence.Read<Geofence>().RadiusMeters;
                result.Add(new(condition.Operator == "Inside" ? inside : !inside, $"距离围栏中心 {Math.Round(distance)} 米。", fix.ObservedAt));
                continue;
            }
            if (condition.Kind == "Offline")
            {
                var connection = await devices.GetConnectionStateAsync(tenantId, device.Id, ct);
                result.Add(new(connection.Connectivity == DeviceConnectivity.Offline || connection.LastSeenAt is { } seen && now - seen >= maxAge,
                    connection.Connectivity == DeviceConnectivity.Unknown ? "尚无连接记录。" : $"{connection.Connectivity}", connection.LastSeenAt));
                continue;
            }
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", condition.DeviceId, ct);
            var state = await latest.GetAsync(tenantId, device.Id, ct);
            var candidates = state.Where(p => string.IsNullOrWhiteSpace(condition.PointId) || p.PointId == condition.PointId).ToArray();
            var sample = candidates.OrderByDescending(p => p.ObservedAt).FirstOrDefault();
            if (condition.Kind == "NoData")
            {
                var observed = sample?.ObservedAt ?? device.ActivatedAt ?? device.CreatedAt;
                if (sample is not null && (observed > now.AddSeconds(60) || (sample.Quality != TelemetryQuality.Good || sample.Value.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) && now - observed < maxAge))
                { result.Add(new(null, "上报时间或质量无效，不能判定数据恢复。", observed)); continue; }
                result.Add(new(now - observed >= maxAge, sample is null ? "激活后尚未收到数据。" : "以上次数据采集时间判定。", observed));
            }
            else if (sample is null || sample.Quality != TelemetryQuality.Good || now - sample.ObservedAt > maxAge || sample.ObservedAt > now
                || !sample.Value.TryGetDouble(out var value) || !double.IsFinite(value)) result.Add(new(null, "点位数据缺失、过期或质量不合格。", sample?.ObservedAt));
            else result.Add(new(new RulePredicate(condition.PointId!, Enum.Parse<RuleComparison>(condition.Operator), condition.Threshold).Evaluate(value),
                $"{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}", sample.ObservedAt));
        }
        return result;
    }

    private static bool? Matches(SceneDefinition definition, IReadOnlyList<SceneConditionEvidence> evidence)
    {
        if (evidence.Count == 0) return true;
        if (definition.MatchMode == "All") return evidence.Any(e => e.Matched == false) ? false : evidence.Any(e => e.Matched == null) ? null : true;
        return evidence.Any(e => e.Matched == true) ? true : evidence.Any(e => e.Matched == null) ? null : false;
    }

    public async ValueTask<PlatformDocument> RunNowAsync(PlatformDocument row, ActorPrincipal actor, string requestId, CancellationToken ct)
    {
        var scene = row.Read<SceneState>();
        if (!scene.Enabled) throw new DomainRuleException("scene.disabled", "场景已停用，请先启用。");
        await ValidateResourcesAsync(row.TenantId, scene.Definition, actor, true, ct);
        var evidence = await EvaluateAsync(row.TenantId, scene.Definition, actor, ct);
        if (Matches(scene.Definition, evidence) != true) throw new DomainRuleException("scene.conditions_not_met", "当前条件不满足，未执行任何动作。");
        var pending = new ScenePendingExecution(DocumentData.StableId($"scene-manual:{row.TenantId}:{row.Id}:{requestId}"), scene.Definition, time.GetUtcNow(), false, "手动执行");
        return await QueueExecutionAsync(row.TenantId, row.Id, actor.SubjectId, pending, ct);
    }

    public async ValueTask ProcessScenesAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await store.QueryAsync(null, Scenes, new(1, 100, DueBefore: now), ct);
        foreach (var candidate in due.Items)
        {
            var scene = candidate.Read<SceneState>();
            if (scene.Pending is { } pending)
            {
                await QueueExecutionAsync(candidate.TenantId, candidate.Id, scene.OwnerSubject, pending, ct);
                var nextScene = scene with { Pending = null };
                await store.TrySaveAsync(candidate with
                {
                    State = scene.Enabled ? "Enabled" : "Disabled",
                    DueAt = scene.Enabled ? scene.NextScheduledAt ?? now.AddSeconds(5) : null,
                    Data = DocumentData.Write(nextScene),
                    Revision = candidate.Revision + 1,
                    UpdatedAt = now
                }, candidate.Revision, ct);
                continue;
            }
            if (!scene.Enabled) continue;
            try
            {
                var actor = actors.Resolve(scene.OwnerSubject);
                await ValidateResourcesAsync(candidate.TenantId, scene.Definition, actor, true, ct);
                var evidence = await EvaluateAsync(candidate.TenantId, scene.Definition, actor, ct);
                var match = Matches(scene.Definition, evidence);
                var scheduled = scene.Definition.Trigger == "Schedule";
                var matchedSince = match == true ? scene.MatchedSince ?? now : match == false ? null : scene.MatchedSince;
                var ready = match == true && (scheduled || now - matchedSince >= TimeSpan.FromSeconds(scene.Definition.DurationSeconds));
                var cooldown = scene.LastTriggeredAt is null || now - scene.LastTriggeredAt >= TimeSpan.FromSeconds(scene.Definition.CooldownSeconds);
                var trigger = scheduled || ready && cooldown && (!scene.LastMatched || scene.Definition.RepeatWhileMatched);
                var skip = scheduled && (match != true || scene.Definition.Schedule!.MisfirePolicy == "Skip" && now - scene.NextScheduledAt > TimeSpan.FromMinutes(1));
                var nextAt = scheduled ? SceneClock.Next(scene.Definition.Schedule!, now, scene.CreatedAt) : (DateTimeOffset?)null;
                var definition = scene.Definition;
                pending = trigger ? new(DocumentData.StableId($"scene:{candidate.Id}:{candidate.Revision}"), definition, scene.NextScheduledAt ?? now,
                    skip, skip ? "错过执行窗口或当前条件不满足。" : scheduled ? "计划触发" : "条件触发") : null;
                var next = scene with
                {
                    NextScheduledAt = nextAt,
                    Pending = pending,
                    LastError = null,
                    MatchedSince = matchedSince,
                    LastMatched = match == false ? false : trigger && !skip ? true : scene.LastMatched,
                    LastTriggeredAt = trigger && !skip ? now : scene.LastTriggeredAt,
                    Enabled = scheduled && nextAt is null ? false : scene.Enabled
                };
                var updated = candidate with
                {
                    State = pending is not null ? "Queuing" : next.Enabled ? "Enabled" : "Completed",
                    DueAt = pending is not null ? now : next.Enabled ? nextAt ?? now.AddSeconds(5) : null,
                    Data = DocumentData.Write(next),
                    Revision = candidate.Revision + 1,
                    UpdatedAt = now
                };
                if (!await store.TrySaveAsync(updated, candidate.Revision, ct)) continue;
                if (match == false) await RecoverSceneAlarmsAsync(candidate.TenantId, candidate.Id, definition, ct);
                if (pending is not null)
                {
                    await QueueExecutionAsync(candidate.TenantId, candidate.Id, scene.OwnerSubject, pending, ct);
                    await store.TrySaveAsync(updated with
                    {
                        State = next.Enabled ? "Enabled" : "Completed",
                        DueAt = next.Enabled ? nextAt ?? now.AddSeconds(5) : null,
                        Data = DocumentData.Write(next with { Pending = null }),
                        Revision = updated.Revision + 1
                    }, updated.Revision, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                var failed = scene with { LastError = "场景校验或数据查询失败，请检查权限、设备、渠道与参数。" };
                await store.TrySaveAsync(candidate with { State = "Error", DueAt = now.AddMinutes(1), Data = DocumentData.Write(failed), Revision = candidate.Revision + 1, UpdatedAt = now }, candidate.Revision, ct);
            }
        }
    }

    private async ValueTask<PlatformDocument> QueueExecutionAsync(Guid tenantId, Guid sceneId, string owner, ScenePendingExecution pending, CancellationToken ct)
    {
        var existing = await store.FindAsync(tenantId, Executions, pending.RunId, ct);
        if (existing is not null) return existing;
        var now = time.GetUtcNow();
        var run = new SceneExecution(sceneId, pending.Definition.Name, owner, pending.Definition, pending.ScheduledAt,
            now.AddSeconds(pending.Definition.ExecutionTimeoutSeconds), pending.Definition.Actions.Select(action =>
                new SceneActionResult(action.ActionId, action.Name, action.Kind, pending.Skipped ? "Skipped" : "Pending", Detail: pending.Reason)).ToArray(),
            pending.Reason ?? "触发", pending.Skipped ? now : null);
        var row = new PlatformDocument(pending.RunId, tenantId, Executions, run.SceneName, pending.Skipped ? "Skipped" : "Pending",
            pending.Skipped ? null : now, DocumentData.Write(run), 1, now, sceneId);
        if (!await store.TrySaveAsync(row, 0, ct)) return (await store.FindAsync(tenantId, Executions, pending.RunId, ct))!;
        return row;
    }

    public async ValueTask ProcessExecutionsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var candidate in (await store.QueryAsync(null, Executions, new(1, 100, DueBefore: now), ct)).Items)
        {
            var row = candidate with { State = "Running", DueAt = now.AddMinutes(2), Revision = candidate.Revision + 1, UpdatedAt = now };
            if (!await store.TrySaveAsync(row, candidate.Revision, ct)) continue;
            var run = row.Read<SceneExecution>(); var results = run.Actions.ToArray();
            for (var index = 0; index < results.Length; index++)
            {
                var result = results[index]; var action = run.Definition.Actions[index];
                if (result.Status is "Succeeded" or "ProviderAccepted" or "Skipped") continue;
                if (result.Status is "Failed" or "TimedOut") { if (!run.Definition.ContinueOnFailure) break; continue; }
                try
                {
                    if (now >= run.Deadline) result = result with { Status = "TimedOut", Detail = "场景已超过执行期限。" };
                    else
                    {
                        var actor = actors.Resolve(run.OwnerSubject);
                        await ValidateResourcesAsync(row.TenantId, run.Definition, actor, true, ct);
                        result = await ExecuteActionAsync(row, run, action, result, ct);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is DomainRuleException or ResourceNotFoundException or AccessDeniedException)
                { result = result with { Status = "Failed", Detail = error.Message }; }
                catch (Exception) { result = result with { Status = "Failed", Detail = "动作执行失败，请检查配置后重试。" }; }
                results[index] = result with { UpdatedAt = time.GetUtcNow() };
                run = run with { Actions = results.ToArray() };
                var saved = row with { Data = DocumentData.Write(run), DueAt = time.GetUtcNow().AddMinutes(2), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() };
                if (!await store.TrySaveAsync(saved, row.Revision, ct)) break;
                row = saved;
                if (result.Status is "Queued" or "Running" || result.Status is "Failed" or "TimedOut" && !run.Definition.ContinueOnFailure) break;
            }
            var failed = results.Any(r => r.Status is "Failed" or "TimedOut");
            var waiting = results.Any(r => r.Status is "Pending" or "Queued" or "Running");
            var stopped = failed && !run.Definition.ContinueOnFailure;
            if (stopped) run = run with { Actions = results.Select(r => r.Status == "Pending" ? r with { Status = "Skipped", Detail = "前序动作失败。" } : r).ToArray() };
            var state = stopped || failed && !waiting ? "Failed" : waiting ? "Waiting" : "Succeeded";
            run = run with { CompletedAt = state is "Failed" or "Succeeded" ? time.GetUtcNow() : null };
            await store.TrySaveAsync(row with
            {
                State = state,
                DueAt = state == "Waiting" ? time.GetUtcNow().AddSeconds(2) : null,
                Data = DocumentData.Write(run),
                Revision = row.Revision + 1,
                UpdatedAt = time.GetUtcNow()
            }, row.Revision, ct);
        }
    }

    private async ValueTask<SceneActionResult> ExecuteActionAsync(PlatformDocument row, SceneExecution run,
        SceneAction action, SceneActionResult result, CancellationToken ct)
    {
        if (action.Kind == "Command")
        {
            if (result.ReferenceId is not { } commandId)
            {
                var device = await devices.GetRequiredAsync(row.TenantId, action.DeviceId!.Value, ct);
                var profile = await products.GetRequiredAsync(row.TenantId, device.ProductProfileId, ct);
                var function = profile.Functions.First(f => f.FunctionId == action.FunctionId);
                var submitted = await commands.SubmitAsync(new(row.TenantId, device.Id, profile.Id, function, action.Parameters!.Value,
                    $"scene:{row.Id}:{action.ActionId}:{result.Attempt}", $"scene:{row.Id}", run.Deadline < time.GetUtcNow().AddMilliseconds(function.TimeoutMilliseconds) ? run.Deadline : time.GetUtcNow().AddMilliseconds(function.TimeoutMilliseconds)), ct);
                commandId = submitted.Command.Id;
            }
            var command = await commands.GetRequiredAsync(row.TenantId, commandId, ct);
            return result with
            {
                ReferenceId = commandId,
                Status = command.Status == DeviceCommandStatus.Succeeded ? "Succeeded" : command.IsTerminal ? "Failed" : "Running",
                Detail = command.IsTerminal ? command.ResultMessage ?? command.Status.ToString() : "等待设备实际执行回执。"
            };
        }
        if (action.Kind == "Notification")
        {
            var delivery = result.ReferenceId is { } id ? await store.FindAsync(row.TenantId, NotificationService.Deliveries, id, ct) : null;
            delivery ??= await notifications.EnqueueAsync(row.TenantId, action.ChannelId!.Value, run.SceneName, string.IsNullOrWhiteSpace(action.Message) ? action.Name : action.Message,
                run.OwnerSubject, "Scene", row.Id, $"scene:{row.Id}:{action.ActionId}:{result.Attempt}", ct, run.Deadline);
            return result with
            {
                ReferenceId = delivery.Id,
                Status = delivery.State == "ProviderAccepted" ? "ProviderAccepted" : delivery.State is "Failed" or "Unknown" or "PartiallyAccepted" or "Expired" ? "Failed" : "Queued",
                Detail = delivery.State == "ProviderAccepted" ? "通知服务商已受理。" : delivery.Read<NotificationDelivery>().Attempts.LastOrDefault()?.Detail ?? "通知已加入投递队列。"
            };
        }
        var correlation = $"scene:{row.Id}:{action.ActionId}"; var now = time.GetUtcNow();
        var alarm = await alarms.FindOpenAsync(row.TenantId, run.SceneId, action.DeviceId!.Value, ct);
        if (alarm?.CorrelationId != correlation)
        {
            alarm = alarm is null ? new(DocumentData.StableId(correlation), row.TenantId, Guid.Empty, action.DeviceId.Value,
                "scene." + run.SceneId.ToString("N"), Enum.Parse<AlarmSeverity>(action.Severity), AlarmStatus.Active,
                string.IsNullOrWhiteSpace(action.Message) ? run.SceneName : action.Message, correlation, 1, now, now, null, null, null, null, run.SceneId)
                : alarm.Occur(correlation, string.IsNullOrWhiteSpace(action.Message) ? run.SceneName : action.Message, now);
            await alarms.UpsertAsync(alarm, ct);
            await PublishAlarmAsync(alarm, AlarmLifecycleChange.Active, ct);
        }
        return result with { Status = "Succeeded", ReferenceId = alarm.Id, Detail = "已创建活动告警，可在告警工单中处置。" };
    }

    public async ValueTask<Alarm> ResolveAlarmAsync(Guid tenantId, Guid alarmId, string comment, ActorPrincipal actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(comment) || comment.Trim().Length is < 3 or > 2000) throw new DomainRuleException("scene.resolution_required", "请填写至少3字的恢复核验说明。");
        var alarm = await alarms.FindAsync(tenantId, alarmId, ct) ?? throw new ResourceNotFoundException("alarm.not_found", "告警不存在。");
        if (alarm.SceneId is not { } sceneId) throw new DomainRuleException("scene.alarm_origin_invalid", "此告警由指标规则产生，请等待实际数据恢复。");
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", alarm.DeviceId, ct);
        var scene = await store.FindAsync(tenantId, Scenes, sceneId, ct);
        if (scene is not null && scene.State is not ("Disabled" or "Archived"))
        {
            var definition = scene.Read<SceneState>().Definition;
            if (definition.Conditions.Count > 0 && Matches(definition, await EvaluateAsync(tenantId, definition, actor, ct)) != false)
                throw new DomainRuleException("scene.alarm_not_recovered", "当前触发条件尚未明确恢复；缺失或过期数据不能作为恢复证据。");
        }
        var recovered = alarm.Recover(time.GetUtcNow());
        if (recovered != alarm) { await alarms.UpsertAsync(recovered, ct); await PublishAlarmAsync(recovered, AlarmLifecycleChange.Recovered, ct); }
        return recovered;
    }

    private async ValueTask RecoverSceneAlarmsAsync(Guid tenantId, Guid sceneId, SceneDefinition definition, CancellationToken ct)
    {
        foreach (var deviceId in definition.Actions.Where(a => a.Kind == "Alarm").Select(a => a.DeviceId!.Value).Distinct())
        {
            var alarm = await alarms.FindOpenAsync(tenantId, sceneId, deviceId, ct);
            if (alarm is null) continue;
            var recovered = alarm.Recover(time.GetUtcNow()); await alarms.UpsertAsync(recovered, ct);
            await PublishAlarmAsync(recovered, AlarmLifecycleChange.Recovered, ct);
        }
    }

    private async ValueTask PublishAlarmAsync(Alarm alarm, AlarmLifecycleChange change, CancellationToken ct)
    {
        await alarmObserver.ObserveAsync(alarm, change, ct);
        await realtime.PublishAsync(new(alarm.TenantId, "alarm.updated", "alarm", alarm.Id, alarm.CorrelationId, time.GetUtcNow(),
            DocumentData.Write(new { alarm.Id, alarm.SceneId, status = alarm.Status.ToString(), alarm.Message })), ct);
    }

    internal static DomainRuleException Conflict() => new("scene.revision_conflict", "场景或执行记录已改变，请刷新后重试。");
}
