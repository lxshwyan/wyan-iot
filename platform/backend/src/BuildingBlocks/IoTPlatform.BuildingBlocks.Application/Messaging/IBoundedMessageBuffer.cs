namespace IoTPlatform.BuildingBlocks.Application.Messaging;

public interface IBoundedMessageBuffer<T>
{
    ValueTask WriteAsync(T message, CancellationToken cancellationToken = default);

    IAsyncEnumerable<T> ReadAllAsync(CancellationToken cancellationToken = default);
}
