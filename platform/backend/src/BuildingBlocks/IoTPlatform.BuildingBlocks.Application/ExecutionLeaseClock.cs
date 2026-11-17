namespace IoTPlatform.BuildingBlocks.Application;

public interface IExecutionLeaseClock
{
    ValueTask<DateTimeOffset> UtcNowAsync(CancellationToken cancellationToken = default);
}
