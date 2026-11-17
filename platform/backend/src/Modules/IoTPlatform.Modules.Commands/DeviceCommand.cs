using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;

namespace IoTPlatform.Modules.Commands;

public enum DeviceCommandStatus
{
    Accepted = 1,
    Dispatching = 2,
    Sent = 3,
    DeviceAcknowledged = 4,
    Verifying = 5,
    Succeeded = 10,
    Rejected = 11,
    Failed = 12,
    TimedOut = 13,
    Expired = 14,
    Cancelled = 15
}

public sealed record DeviceCommand(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    Guid ProfileId,
    string CommandType,
    JsonElement Parameters,
    CommandSuccessCriterion SuccessCriterion,
    bool Idempotent,
    bool Retryable,
    string? ReadbackExpression,
    DeviceCommandStatus Status,
    IReadOnlyDictionary<string, JsonElement> Output,
    string? ResultCode,
    string? ResultMessage,
    string IdempotencyKey,
    string CorrelationId,
    int AttemptCount,
    int MaxAttempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset Deadline,
    DateTimeOffset? DispatchedAt,
    DateTimeOffset? CompletedAt,
    long Revision)
{
    public bool IsTerminal => Status is >= DeviceCommandStatus.Succeeded;

    public static DeviceCommand Create(
        Guid id,
        Guid tenantId,
        Guid deviceId,
        Guid profileId,
        FunctionDefinition definition,
        JsonElement parameters,
        string idempotencyKey,
        string correlationId,
        DateTimeOffset now,
        DateTimeOffset? requestedDeadline)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || deviceId == Guid.Empty || profileId == Guid.Empty)
            throw new DomainRuleException("command.identifier_required", "Command, tenant, device and profile identifiers are required.");
        var key = idempotencyKey.Trim();
        if (key.Length is < 8 or > 200)
            throw new DomainRuleException("command.idempotency_key_invalid", "Idempotency-Key must contain 8 to 200 characters.");
        var deadline = requestedDeadline ?? now.AddMilliseconds(definition.TimeoutMilliseconds);
        var maximumDeadline = now.AddMilliseconds(definition.TimeoutMilliseconds);
        if (deadline <= now || deadline > maximumDeadline)
            throw new DomainRuleException("command.deadline_invalid", "Command deadline must be in the future and within the profile timeout.");
        return new DeviceCommand(
            id, tenantId, deviceId, profileId, definition.FunctionId, parameters.Clone(), definition.SuccessCriterion,
            definition.Idempotent, definition.Retryable, definition.ReadbackExpression, DeviceCommandStatus.Accepted,
            new Dictionary<string, JsonElement>(), null, null, key, correlationId, 0,
            definition.Retryable && definition.Idempotent ? 3 : 1, now, deadline, null, null, 1);
    }

    public DeviceCommand BeginDispatch(DateTimeOffset now)
    {
        EnsureStatus(DeviceCommandStatus.Accepted);
        if (now >= Deadline) return Complete(DeviceCommandStatus.Expired, "command.expired", "Command expired before dispatch.", now);
        return this with { Status = DeviceCommandStatus.Dispatching, AttemptCount = AttemptCount + 1, DispatchedAt = DispatchedAt ?? now, Revision = Revision + 1 };
    }

    public DeviceCommand ApplyResult(CommandTransportResult result, DateTimeOffset now)
    {
        if (Status != DeviceCommandStatus.Dispatching)
            throw new DomainRuleException("command.transition_invalid", "Only a dispatching command can accept a transport result.");
        if (!result.Accepted)
            return Complete(DeviceCommandStatus.Rejected, result.Code ?? "command.rejected", result.Message, now, result.Output);
        if (result.PendingDeviceReply)
        {
            if (SuccessCriterion == CommandSuccessCriterion.Accepted)
                return Complete(DeviceCommandStatus.Succeeded, result.Code ?? "command.sent", result.Message, now, result.Output);
            return this with
            {
                Status = DeviceCommandStatus.Sent,
                Output = result.Output,
                ResultCode = result.Code ?? "command.sent",
                ResultMessage = result.Message,
                Revision = Revision + 1,
            };
        }
        return ApplyAcknowledgedResult(result, now);
    }

    public DeviceCommand ApplyDeviceReply(CommandTransportResult result, DateTimeOffset now)
    {
        if (Status is not DeviceCommandStatus.Dispatching
            and not DeviceCommandStatus.Sent
            and not DeviceCommandStatus.DeviceAcknowledged
            and not DeviceCommandStatus.Verifying)
        {
            throw new DomainRuleException(
                "command.transition_invalid",
                "Only a command awaiting a device reply can accept a device result.");
        }
        if (!result.Accepted)
            return Complete(DeviceCommandStatus.Rejected, result.Code ?? "command.rejected", result.Message, now, result.Output);
        return ApplyAcknowledgedResult(result, now);
    }

    public DeviceCommand Timeout(DateTimeOffset now)
    {
        if (IsTerminal || now < Deadline) return this;
        return Complete(DeviceCommandStatus.TimedOut, "command.timeout", "Command deadline elapsed while awaiting a device reply.", now);
    }

    private DeviceCommand ApplyAcknowledgedResult(CommandTransportResult result, DateTimeOffset now)
    {
        if (!result.DeviceAcknowledged && SuccessCriterion is not CommandSuccessCriterion.Accepted)
            return Complete(DeviceCommandStatus.Failed, result.Code ?? "command.not_acknowledged", result.Message, now, result.Output);
        if (SuccessCriterion == CommandSuccessCriterion.StateConfirmed && !result.StateConfirmed)
            return Complete(DeviceCommandStatus.Failed, result.Code ?? "command.readback_mismatch", result.Message ?? "State readback did not match.", now, result.Output);
        return Complete(DeviceCommandStatus.Succeeded, result.Code ?? "command.succeeded", result.Message, now, result.Output);
    }

    public DeviceCommand Fail(Exception exception, DateTimeOffset now)
    {
        if (now >= Deadline)
            return Complete(DeviceCommandStatus.TimedOut, "command.timeout", "Command deadline elapsed.", now);
        if (Retryable && Idempotent && AttemptCount < MaxAttempts)
            return this with { Status = DeviceCommandStatus.Accepted, ResultCode = "command.retry_scheduled", ResultMessage = exception.Message, Revision = Revision + 1 };
        return Complete(DeviceCommandStatus.Failed, "command.transport_failed", exception.Message, now);
    }

    public DeviceCommand Cancel(DateTimeOffset now)
    {
        if (IsTerminal) return this;
        if (Status is DeviceCommandStatus.Sent or DeviceCommandStatus.DeviceAcknowledged or DeviceCommandStatus.Verifying)
            throw new DomainRuleException("command.cancel_too_late", "Command has already reached the device and cannot be safely cancelled.");
        return Complete(DeviceCommandStatus.Cancelled, "command.cancelled", "Command was cancelled.", now);
    }

    private DeviceCommand Complete(DeviceCommandStatus status, string code, string? message, DateTimeOffset now, IReadOnlyDictionary<string, JsonElement>? output = null) =>
        this with { Status = status, ResultCode = code, ResultMessage = message, Output = output ?? Output, CompletedAt = now, Revision = Revision + 1 };

    private void EnsureStatus(DeviceCommandStatus expected)
    {
        if (Status != expected)
            throw new DomainRuleException("command.transition_invalid", $"Expected {expected}, found {Status}.");
    }
}

public sealed record CommandTransportResult(
    bool Accepted,
    bool DeviceAcknowledged,
    bool StateConfirmed,
    IReadOnlyDictionary<string, JsonElement> Output,
    string? Code = null,
    string? Message = null,
    bool PendingDeviceReply = false);

public sealed record BatchCommandTask(
    Guid Id,
    Guid TenantId,
    string CommandType,
    int MaxConcurrency,
    IReadOnlyList<Guid> CommandIds,
    DateTimeOffset CreatedAt,
    bool CancellationRequested,
    DateTimeOffset? CompletedAt,
    string IdempotencyKey = "");
