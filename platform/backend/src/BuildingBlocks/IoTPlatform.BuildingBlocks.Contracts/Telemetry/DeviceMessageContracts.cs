using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Contracts.Telemetry;

public enum DeviceMessageKind
{
    Telemetry,
    Event,
    State,
    CommandResult
}

public enum DeviceMessageSource
{
    Driver,
    Gateway,
    Device,
    Simulator,
    Integration,
    Calculation
}

public enum TelemetryQuality
{
    Good,
    Uncertain,
    Bad,
    Offline
}

public sealed record DevicePointMetadata(DateTimeOffset ObservedAt, TelemetryQuality Quality, long? Sequence = null, bool SuppressHistory = false);

public sealed record DeviceMessageEnvelope(
    string SchemaVersion,
    string MessageId,
    Guid TenantId,
    Guid DeviceId,
    Guid? GatewayId,
    Guid ProfileId,
    int ProfileVersion,
    DeviceMessageKind Kind,
    DeviceMessageSource Source,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    TelemetryQuality Quality,
    string CorrelationId,
    IReadOnlyDictionary<string, JsonElement> Payload,
    string? EventType = null,
    bool Backfill = false)
{
    public IReadOnlyDictionary<string, DevicePointMetadata>? PointMetadata { get; init; }
    public DevicePointMetadata MetadataFor(string pointId) => PointMetadata?.GetValueOrDefault(pointId)
        ?? new DevicePointMetadata(ObservedAt, Quality, Sequence);
}

public sealed record IngestDeviceMessageRequest(
    string SchemaVersion,
    string MessageId,
    Guid TenantId,
    Guid DeviceId,
    Guid? GatewayId,
    Guid ProfileId,
    int ProfileVersion,
    string Kind,
    string Source,
    DateTimeOffset ObservedAt,
    long? Sequence,
    string Quality,
    string? CorrelationId,
    IReadOnlyDictionary<string, JsonElement> Payload,
    string? EventType = null);

public sealed record IngestionReceiptResponse(
    string MessageId,
    string Status,
    bool Duplicate,
    bool AppliedToLatest,
    bool Late,
    DateTimeOffset ReceivedAt);

public sealed record LatestPointValueResponse(
    Guid TenantId,
    Guid DeviceId,
    string PointId,
    JsonElement Value,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    string Quality,
    string Source,
    string MessageId);

public sealed record DeviceShadowResponse(
    Guid TenantId,
    Guid DeviceId,
    IReadOnlyDictionary<string, JsonElement> Desired,
    long DesiredVersion,
    IReadOnlyDictionary<string, JsonElement> Reported,
    long ReportedVersion,
    DateTimeOffset UpdatedAt);

public sealed record UpdateDesiredShadowRequest(
    long ExpectedVersion,
    IReadOnlyDictionary<string, JsonElement> Values);

public sealed record TelemetryHistoryItemResponse(
    string MessageId,
    Guid TenantId,
    Guid DeviceId,
    string PointId,
    JsonElement Value,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    string Quality,
    string Source,
    bool Late);

public sealed record TelemetryAggregateResponse(
    DateTimeOffset BucketStart,
    int Count,
    double? Minimum,
    double? Maximum,
    double? Average,
    double? Sum,
    string Quality);

public sealed record DeviceEventResponse(
    string MessageId,
    Guid TenantId,
    Guid DeviceId,
    Guid? GatewayId,
    Guid ProfileId,
    int ProfileVersion,
    string EventType,
    JsonElement Payload,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    long? Sequence,
    string Quality,
    string Source,
    string CorrelationId);
