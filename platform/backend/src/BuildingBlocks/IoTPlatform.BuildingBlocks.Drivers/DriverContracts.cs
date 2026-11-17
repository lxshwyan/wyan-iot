using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Drivers;

public enum DriverDataQuality
{
    Good,
    Uncertain,
    Bad,
    NotConnected,
    Timeout,
    ChecksumError,
    ProtocolError
}

public enum DriverConnectionStatus
{
    Connecting,
    Online,
    Offline,
    Faulted
}

public sealed record DriverPoint(string PointId, string Address, string DataType, int Length = 0)
{
    public double Scale { get; init; } = 1;
    public double Offset { get; init; }
    public bool Writable { get; init; } = true;
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
}

public sealed record DriverStartContext(
    Guid InstanceId,
    Guid TenantId,
    Guid DeviceId,
    string ExternalId,
    Guid ProfileVersionId,
    JsonElement TransportConfig,
    JsonElement DeviceConfig,
    IReadOnlyList<DriverPoint> Points);

public sealed record DriverReadRequest(IReadOnlyList<DriverPoint> Points);

public sealed record DriverWriteItem(DriverPoint Point, JsonElement Value);

public sealed record DriverWriteRequest(IReadOnlyList<DriverWriteItem> Items);

public sealed record DriverCommandRequest(
    string CommandType,
    JsonElement Parameters,
    string IdempotencyKey,
    DateTimeOffset Deadline);

public sealed record DriverValue(
    string PointId,
    JsonElement Value,
    DateTimeOffset ObservedAt,
    DriverDataQuality Quality,
    long? Sequence = null);

public sealed record DriverReadResult(
    bool Succeeded,
    IReadOnlyList<DriverValue> Values,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    byte[]? RequestFrame = null,
    byte[]? ResponseFrame = null,
    IReadOnlyDictionary<string, JsonElement>? Metadata = null);

public sealed record DriverOperationResult(
    bool Succeeded,
    string Status,
    IReadOnlyDictionary<string, JsonElement> Output,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    JsonElement? EchoValue = null,
    byte[]? RequestFrame = null,
    byte[]? ResponseFrame = null);

public sealed record DiscoveredDevice(
    string ExternalId,
    string Name,
    string Kind,
    JsonElement TransportConfig,
    JsonElement DeviceConfig,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record DriverPushMessage(
    string MessageId,
    Guid DeviceId,
    IReadOnlyList<DriverValue> Values,
    string? EventType,
    JsonElement? EventPayload,
    DateTimeOffset ReceivedAt);

public sealed record DriverConnectionChange(
    Guid DeviceId,
    DriverConnectionStatus Status,
    string? Reason,
    DateTimeOffset OccurredAt);

public interface IDriverDataSink
{
    ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken);

    ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken);

    ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken);
}

public interface IPlatformDeviceDriver : IAsyncDisposable
{
    DriverManifest Manifest { get; }

    ValueTask StartAsync(DriverStartContext context, IDriverDataSink sink, CancellationToken cancellationToken);

    ValueTask StopAsync(CancellationToken cancellationToken);

    ValueTask<DriverReadResult> ReadAsync(DriverReadRequest request, CancellationToken cancellationToken);

    ValueTask<DriverOperationResult> WriteAsync(DriverWriteRequest request, CancellationToken cancellationToken);

    ValueTask<DriverOperationResult> InvokeAsync(DriverCommandRequest request, CancellationToken cancellationToken);

    IAsyncEnumerable<DiscoveredDevice> DiscoverAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Optional driver capability used by bounded diagnostic sessions. Drivers that allocate
/// raw protocol frames should keep diagnostics disabled outside an active session.
/// </summary>
public interface IPlatformDriverDiagnostics
{
    void SetDiagnostics(bool enabled);
}

public interface IPlatformDriverFactory
{
    DriverManifest Manifest { get; }

    IPlatformDeviceDriver Create();
}
