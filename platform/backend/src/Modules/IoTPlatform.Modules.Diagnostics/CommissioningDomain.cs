using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Diagnostics;

public enum DeviceCommissioningStatus
{
    Queued = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
    Cancelled = 5,
}

public enum DeviceCommissioningStageKind
{
    ConfigurationPrecheck = 1,
    DriverResolution = 2,
    Connection = 3,
    PointRead = 4,
    CommandRoundtrip = 5,
    // Appended to keep the persisted numeric values of the original stages stable.
    Discovery = 6,
}

public enum DeviceCommissioningStageStatus
{
    Pending = 1,
    Running = 2,
    Passed = 3,
    Failed = 4,
    Skipped = 5,
    Cancelled = 6,
}

public sealed record DeviceCommissioningStage(
    DeviceCommissioningStageKind Kind,
    DeviceCommissioningStageStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    double? DurationMilliseconds,
    string Summary,
    string? Evidence,
    string? ErrorCode,
    string? ErrorMessage,
    string? Remediation);

public sealed record DeviceCommissioningCommand(
    string CommandType,
    string ParametersJson);

public sealed record DeviceCommissioningRun(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    string CreatedBy,
    string AssignedGatewayId,
    DeviceCommissioningStatus Status,
    IReadOnlyList<string> PointIds,
    DeviceCommissioningCommand? Command,
    Guid? CommandId,
    bool CancellationRequested,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset PurgeAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    IReadOnlyList<DeviceCommissioningStage> Stages,
    string? ErrorCode,
    string? ErrorMessage,
    long Revision)
{
    public bool IsTerminal => Status is DeviceCommissioningStatus.Succeeded
        or DeviceCommissioningStatus.Failed
        or DeviceCommissioningStatus.Cancelled;

    public string EffectiveStatus(DateTimeOffset now) =>
        !IsTerminal && ExpiresAt <= now ? "Expired" : Status.ToString();

    public static DeviceCommissioningRun Create(
        Guid id,
        Guid tenantId,
        Guid deviceId,
        string createdBy,
        string assignedGatewayId,
        IReadOnlyList<string> pointIds,
        DeviceCommissioningCommand? command,
        int timeoutSeconds,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || deviceId == Guid.Empty)
            throw new DomainRuleException("commissioning.identifier_required", "调试任务、租户和设备标识不能为空。");
        var actor = Normalize(createdBy, 200, "commissioning.actor_invalid", "调试发起人标识长度必须在 1 到 200 之间。");
        var gateway = Normalize(assignedGatewayId, 128, "commissioning.gateway_invalid", "目标 Gateway 标识长度必须在 1 到 128 之间。");
        if (timeoutSeconds is < 30 or > 600)
            throw new DomainRuleException("commissioning.timeout_invalid", "现场调试超时必须在 30 秒到 10 分钟之间。");
        var points = (pointIds ?? []).Select(item => item?.Trim() ?? string.Empty)
            .Where(item => item.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (points.Length is < 1 or > 20 || points.Any(item => item.Length > 128))
            throw new DomainRuleException("commissioning.points_invalid", "现场调试必须选择 1 到 20 个有效读取点位。");
        if (command is not null)
        {
            var commandType = Normalize(command.CommandType, 128, "commissioning.command_invalid", "调试命令标识长度必须在 1 到 128 之间。");
            try
            {
                using var document = JsonDocument.Parse(command.ParametersJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException();
            }
            catch (JsonException)
            {
                throw new DomainRuleException("commissioning.command_parameters_invalid", "调试命令参数必须是 JSON 对象。");
            }
            command = command with { CommandType = commandType };
        }

        var expiresAt = now.AddSeconds(timeoutSeconds);
        return new DeviceCommissioningRun(
            id, tenantId, deviceId, actor, gateway, DeviceCommissioningStatus.Queued,
            points, command, null, false, now, expiresAt, expiresAt.AddHours(24),
            null, null, CreateStages(command is not null), null, null, 1);
    }

    public DeviceCommissioningRun Claim(DateTimeOffset now) => this with
    {
        Status = DeviceCommissioningStatus.Running,
        StartedAt = now,
        Revision = Revision + 1,
    };

    public DeviceCommissioningRun StartStage(DeviceCommissioningStageKind kind, DateTimeOffset now) =>
        ReplaceStage(kind, stage => stage with
        {
            Status = DeviceCommissioningStageStatus.Running,
            StartedAt = stage.StartedAt ?? now,
            Summary = StageRunningSummary(kind),
            ErrorCode = null,
            ErrorMessage = null,
            Remediation = null,
        });

    public DeviceCommissioningRun PassStage(
        DeviceCommissioningStageKind kind,
        DateTimeOffset now,
        string summary,
        object? evidence = null,
        Guid? commandId = null) => ReplaceStage(kind, stage => stage with
        {
            Status = DeviceCommissioningStageStatus.Passed,
            StartedAt = stage.StartedAt ?? now,
            EndedAt = now,
            DurationMilliseconds = Duration(stage.StartedAt ?? now, now),
            Summary = DiagnosticSanitizer.SafeText(summary) ?? "检查通过",
            Evidence = DiagnosticSanitizer.FormatPayload(evidence),
            ErrorCode = null,
            ErrorMessage = null,
            Remediation = null,
        }) with
        { CommandId = commandId ?? CommandId };

    public DeviceCommissioningRun SkipStage(
        DeviceCommissioningStageKind kind,
        DateTimeOffset now,
        string summary) => ReplaceStage(kind, stage => stage with
        {
            Status = DeviceCommissioningStageStatus.Skipped,
            StartedAt = stage.StartedAt ?? now,
            EndedAt = now,
            DurationMilliseconds = Duration(stage.StartedAt ?? now, now),
            Summary = DiagnosticSanitizer.SafeText(summary) ?? "已跳过",
        });

    public DeviceCommissioningRun Fail(
        DeviceCommissioningStageKind kind,
        DateTimeOffset now,
        string errorCode,
        string errorMessage,
        string remediation,
        object? evidence = null) => ReplaceStage(kind, stage => stage with
        {
            Status = DeviceCommissioningStageStatus.Failed,
            StartedAt = stage.StartedAt ?? now,
            EndedAt = now,
            DurationMilliseconds = Duration(stage.StartedAt ?? now, now),
            Summary = "检查失败",
            Evidence = DiagnosticSanitizer.FormatPayload(evidence),
            ErrorCode = DiagnosticSanitizer.SafeText(errorCode, 200),
            ErrorMessage = DiagnosticSanitizer.SafeText(errorMessage),
            Remediation = DiagnosticSanitizer.SafeText(remediation),
        }).Finish(
            DeviceCommissioningStatus.Failed, now,
            DiagnosticSanitizer.SafeText(errorCode, 200),
            DiagnosticSanitizer.SafeText(errorMessage));

    public DeviceCommissioningRun Succeed(DateTimeOffset now) => Finish(
        DeviceCommissioningStatus.Succeeded, now, null, null);

    public DeviceCommissioningRun Cancel(DateTimeOffset now, string reason = "用户取消了现场调试。")
    {
        var stages = Stages.Select(stage => stage.Status is DeviceCommissioningStageStatus.Pending or DeviceCommissioningStageStatus.Running
            ? stage with
            {
                Status = DeviceCommissioningStageStatus.Cancelled,
                StartedAt = stage.StartedAt ?? now,
                EndedAt = now,
                DurationMilliseconds = Duration(stage.StartedAt ?? now, now),
                Summary = "已取消",
            }
            : stage).ToArray();
        return this with
        {
            Status = DeviceCommissioningStatus.Cancelled,
            CancellationRequested = true,
            EndedAt = now,
            Stages = stages,
            ErrorCode = "commissioning.cancelled",
            ErrorMessage = DiagnosticSanitizer.SafeText(reason),
            Revision = Revision + 1,
        };
    }

    private DeviceCommissioningRun Finish(
        DeviceCommissioningStatus status,
        DateTimeOffset now,
        string? errorCode,
        string? errorMessage)
    {
        var stages = Stages.Select(stage => stage.Status == DeviceCommissioningStageStatus.Pending
            ? stage with
            {
                Status = DeviceCommissioningStageStatus.Skipped,
                StartedAt = now,
                EndedAt = now,
                DurationMilliseconds = 0,
                Summary = status == DeviceCommissioningStatus.Succeeded ? "无需执行" : "前置阶段失败，未执行",
            }
            : stage).ToArray();
        return this with
        {
            Status = status,
            EndedAt = now,
            Stages = stages,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
            Revision = Revision + 1,
        };
    }

    private DeviceCommissioningRun ReplaceStage(
        DeviceCommissioningStageKind kind,
        Func<DeviceCommissioningStage, DeviceCommissioningStage> update)
    {
        if (IsTerminal)
            throw new DomainRuleException("commissioning.already_terminal", "已结束的现场调试不能继续更新。");
        var found = false;
        var stages = Stages.Select(stage =>
        {
            if (stage.Kind != kind) return stage;
            found = true;
            return update(stage);
        }).ToArray();
        if (!found)
            throw new DomainRuleException("commissioning.stage_not_found", "现场调试阶段不存在。");
        return this with { Stages = stages, Revision = Revision + 1 };
    }

    private static IReadOnlyList<DeviceCommissioningStage> CreateStages(bool hasCommand)
    {
        var orderedKinds = new[]
        {
            DeviceCommissioningStageKind.ConfigurationPrecheck,
            DeviceCommissioningStageKind.DriverResolution,
            DeviceCommissioningStageKind.Connection,
            DeviceCommissioningStageKind.Discovery,
            DeviceCommissioningStageKind.PointRead,
            DeviceCommissioningStageKind.CommandRoundtrip,
        };
        var values = orderedKinds.Select(kind => new DeviceCommissioningStage(
            kind,
            kind == DeviceCommissioningStageKind.CommandRoundtrip && !hasCommand
                ? DeviceCommissioningStageStatus.Skipped
                : DeviceCommissioningStageStatus.Pending,
            null, null, null,
            kind == DeviceCommissioningStageKind.CommandRoundtrip && !hasCommand ? "未选择测试命令" : "等待执行",
            null, null, null, null)).ToArray();
        return values;
    }

    private static string StageRunningSummary(DeviceCommissioningStageKind kind) => kind switch
    {
        DeviceCommissioningStageKind.ConfigurationPrecheck => "正在检查设备配置",
        DeviceCommissioningStageKind.DriverResolution => "正在解析驱动版本",
        DeviceCommissioningStageKind.Connection => "正在建立设备连接",
        DeviceCommissioningStageKind.Discovery => "正在发现同一网络或网关下的设备",
        DeviceCommissioningStageKind.PointRead => "正在读取真实点位",
        DeviceCommissioningStageKind.CommandRoundtrip => "正在通过正式命令链路执行并等待回读",
        _ => "正在执行",
    };

    private static double Duration(DateTimeOffset startedAt, DateTimeOffset endedAt) =>
        Math.Round(Math.Max(0, (endedAt - startedAt).TotalMilliseconds), 3);

    private static string Normalize(string? value, int maximum, string code, string message)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 || normalized.Length > maximum)
            throw new DomainRuleException(code, message);
        return normalized;
    }
}
