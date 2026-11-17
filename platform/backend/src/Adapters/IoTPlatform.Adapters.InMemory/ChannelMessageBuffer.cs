using System.Threading.Channels;
using IoTPlatform.BuildingBlocks.Application.Messaging;

namespace IoTPlatform.Adapters.InMemory;

public sealed class ChannelMessageBuffer<T> : IBoundedMessageBuffer<T>
{
    private readonly Channel<T> _channel;

    public ChannelMessageBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    }

    public ValueTask WriteAsync(T message, CancellationToken cancellationToken = default) =>
        _channel.Writer.WriteAsync(message, cancellationToken);

    public IAsyncEnumerable<T> ReadAllAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
