using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Contracts.Commands;

public sealed record SubmitDeviceCommandRequest(
    Guid TenantId,
    Guid DeviceId,
    string CommandType,
    JsonElement Parameters,
    DateTimeOffset? ExpiresAt = null);

public sealed record DeviceCommandResponse(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    Guid ProfileId,
    string CommandType,
    string Status,
    string SuccessCriterion,
    JsonElement Parameters,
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
    long Revision);

public sealed record SubmitBatchCommandRequest(
    Guid TenantId,
    IReadOnlyList<Guid> DeviceIds,
    string CommandType,
    JsonElement Parameters,
    int MaxConcurrency = 8,
    DateTimeOffset? ExpiresAt = null);

public sealed record BatchCommandResponse(
    Guid Id,
    Guid TenantId,
    string CommandType,
    string Status,
    int Total,
    int Pending,
    int Running,
    int Succeeded,
    int Failed,
    int Cancelled,
    int MaxConcurrency,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<DeviceCommandResponse> Items);
