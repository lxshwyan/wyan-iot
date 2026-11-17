using System.Globalization;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Rules;

public sealed record SceneSchedule(string Kind, string TimeZone = "Asia/Shanghai", string? LocalTime = null,
    IReadOnlyList<int>? DaysOfWeek = null, DateTimeOffset? At = null, int IntervalSeconds = 3600,
    string MisfirePolicy = "RunOnce");
public sealed record SceneCondition(Guid DeviceId, string Kind, string? PointId = null, string Operator = "GreaterThan",
    double Threshold = 0, int MaximumAgeSeconds = 300, Guid? GeofenceId = null);
public sealed record SceneAction(string ActionId, string Kind, string Name, Guid? DeviceId = null,
    string? FunctionId = null, JsonElement? Parameters = null, Guid? ChannelId = null, string? Message = null,
    string Severity = "Warning", bool AllowHighRisk = false);
public sealed record SceneDefinition(string Name, string Trigger, SceneSchedule? Schedule,
    IReadOnlyList<SceneCondition> Conditions, string MatchMode, IReadOnlyList<SceneAction> Actions,
    int CooldownSeconds = 300, bool RepeatWhileMatched = false, bool ContinueOnFailure = false,
    int ExecutionTimeoutSeconds = 600, int DurationSeconds = 0)
{
    public SceneDefinition Validate()
    {
        if (Actions is null || Conditions is null || string.IsNullOrWhiteSpace(Name) || Name.Length > 200 || Trigger is not ("Manual" or "Schedule" or "Condition")
            || MatchMode is not ("All" or "Any") || Actions.Count is < 1 or > 16 || Conditions.Count > 16
            || Trigger == "Condition" && Conditions.Count == 0 || CooldownSeconds is < 5 or > 604800
            || ExecutionTimeoutSeconds is < 30 or > 86400 || DurationSeconds is < 0 or > 86400 || Trigger != "Condition" && DurationSeconds != 0)
            throw new DomainRuleException("scene.definition_invalid", "场景名称、触发方式、动作或执行参数无效。");
        if (Trigger == "Schedule") SceneClock.Validate(Schedule ?? throw new DomainRuleException("scene.schedule_required", "请选择执行计划。"));
        foreach (var condition in Conditions)
            if (condition is null || condition.DeviceId == Guid.Empty || condition.Kind is not ("Property" or "Offline" or "NoData" or "Geofence")
                || condition.Kind == "Geofence" && (condition.GeofenceId is null || condition.Operator is not ("Inside" or "Outside"))
                || condition.MaximumAgeSeconds is < 30 or > 604800 || condition.Kind == "Property" && (string.IsNullOrWhiteSpace(condition.PointId)
                    || !Enum.TryParse<RuleComparison>(condition.Operator, out _) || !double.IsFinite(condition.Threshold)))
                throw new DomainRuleException("scene.condition_invalid", "请选择设备、条件和有效数值或时间范围。");
        if (Actions.Any(a => a is null) || Actions.Select(a => a.ActionId).Distinct(StringComparer.Ordinal).Count() != Actions.Count)
            throw new DomainRuleException("scene.action_duplicate", "动作标识不能重复。");
        foreach (var action in Actions)
            if (action is null || string.IsNullOrWhiteSpace(action.ActionId) || action.ActionId.Length > 80 || string.IsNullOrWhiteSpace(action.Name) || action.Name.Length > 200
                || action.Kind is not ("Command" or "Notification" or "Alarm") || action.Message?.Length > 4000
                || action.Kind == "Command" && (action.DeviceId is null || string.IsNullOrWhiteSpace(action.FunctionId) || action.Parameters is not { ValueKind: JsonValueKind.Object })
                || action.Kind == "Notification" && action.ChannelId is null || action.Kind == "Alarm" && action.DeviceId is null
                || !Enum.TryParse<AlarmSeverity>(action.Severity, out _))
                throw new DomainRuleException("scene.action_invalid", "请选择动作目标并填写有效参数。");
        return this with { Name = Name.Trim(), Actions = Actions.Select(action => action.Parameters is null or { ValueKind: JsonValueKind.Undefined } ? action with { Parameters = JsonSerializer.SerializeToElement(new { }) } : action).ToArray() };
    }
}

public sealed record SceneConditionEvidence(bool? Matched, string Detail, DateTimeOffset? ObservedAt);
public sealed record ScenePendingExecution(Guid RunId, SceneDefinition Definition, DateTimeOffset ScheduledAt, bool Skipped, string? Reason);
public sealed record SceneState(SceneDefinition Definition, string OwnerSubject, bool Enabled, DateTimeOffset CreatedAt,
    DateTimeOffset? NextScheduledAt, DateTimeOffset? LastTriggeredAt = null, bool LastMatched = false,
    DateTimeOffset? MatchedSince = null, ScenePendingExecution? Pending = null, string? LastError = null);
public sealed record SceneActionResult(string ActionId, string Name, string Kind, string Status = "Pending", Guid? ReferenceId = null,
    string? Detail = null, int Attempt = 1, DateTimeOffset? UpdatedAt = null);
public sealed record SceneExecution(Guid SceneId, string SceneName, string OwnerSubject, SceneDefinition Definition,
    DateTimeOffset ScheduledAt, DateTimeOffset Deadline, IReadOnlyList<SceneActionResult> Actions,
    string TriggerReason, DateTimeOffset? CompletedAt = null);

public static class SceneClock
{
    public static SceneSchedule Validate(SceneSchedule schedule)
    {
        if (schedule.Kind is not ("Once" or "Daily" or "Weekly" or "Interval") || schedule.MisfirePolicy is not ("Skip" or "RunOnce")
            || schedule.Kind == "Once" && schedule.At is null || schedule.Kind == "Interval" && schedule.IntervalSeconds is < 30 or > 604800
            || schedule.Kind is "Daily" or "Weekly" && !TimeOnly.TryParseExact(schedule.LocalTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || schedule.Kind == "Weekly" && (schedule.DaysOfWeek is not { Count: > 0 } || schedule.DaysOfWeek.Any(day => day is < 0 or > 6)))
            throw new DomainRuleException("scene.schedule_invalid", "计划时间、周期或错过执行策略无效。");
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new DomainRuleException("scene.timezone_invalid", "请选择有效时区。"); }
        return schedule;
    }

    public static DateTimeOffset? Next(SceneSchedule schedule, DateTimeOffset after, DateTimeOffset anchor)
    {
        Validate(schedule);
        if (schedule.Kind == "Once") return schedule.At > after ? schedule.At : null;
        if (schedule.Kind == "Interval")
        {
            var start = schedule.At ?? anchor;
            return start > after ? start : start.AddSeconds((Math.Floor((after - start).TotalSeconds / schedule.IntervalSeconds) + 1) * schedule.IntervalSeconds);
        }
        var zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone);
        var time = TimeOnly.ParseExact(schedule.LocalTime!, "HH:mm", CultureInfo.InvariantCulture);
        var date = TimeZoneInfo.ConvertTime(after, zone).Date;
        for (var day = 0; day <= 8; day++)
        {
            var local = DateTime.SpecifyKind(date.AddDays(day).Add(time.ToTimeSpan()), DateTimeKind.Unspecified);
            if (schedule.Kind == "Weekly" && !schedule.DaysOfWeek!.Contains((int)local.DayOfWeek) || zone.IsInvalidTime(local)) continue;
            // A repeated wall-clock time runs once, at its first UTC occurrence.
            var utc = zone.IsAmbiguousTime(local)
                ? zone.GetAmbiguousTimeOffsets(local).Select(offset => new DateTimeOffset(local, offset).ToUniversalTime()).Min()
                : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
            if (utc > after) return utc;
        }
        return null;
    }

    public static IReadOnlyList<DateTimeOffset> Preview(SceneSchedule schedule, DateTimeOffset after, int count = 5)
    {
        var result = new List<DateTimeOffset>(); var anchor = after;
        for (var i = 0; i < Math.Clamp(count, 1, 10); i++)
        { var next = Next(schedule, after, anchor); if (next is null) break; result.Add(next.Value); after = next.Value; }
        return result;
    }
}
