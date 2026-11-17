namespace IoTPlatform.BuildingBlocks.Application;

public sealed class ResourceNotFoundException(string errorCode, string message) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}
