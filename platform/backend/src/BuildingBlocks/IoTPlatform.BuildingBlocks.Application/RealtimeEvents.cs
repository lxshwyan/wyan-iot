using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Application;

public sealed record PlatformRealtimeEvent(
    Guid TenantId,
    string EventType,
    string ResourceType,
    Guid ResourceId,
    string CorrelationId,
    DateTimeOffset OccurredAt,
    JsonElement Payload);

public interface IPlatformRealtimePublisher
{
    ValueTask PublishAsync(PlatformRealtimeEvent platformEvent, CancellationToken cancellationToken = default);
}

public sealed class NullPlatformRealtimePublisher : IPlatformRealtimePublisher
{
    public ValueTask PublishAsync(PlatformRealtimeEvent platformEvent, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}
