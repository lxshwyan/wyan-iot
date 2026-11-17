namespace IoTPlatform.BuildingBlocks.Application;

public interface IIdGenerator
{
    Guid NewGuid();
}

public sealed class SystemIdGenerator : IIdGenerator
{
    public Guid NewGuid() => Guid.NewGuid();
}
