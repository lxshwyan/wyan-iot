namespace IoTPlatform.BuildingBlocks.Application;

public sealed record ActorPrincipal(
    string SubjectId,
    string? DisplayName,
    bool IsPlatformAdministrator = false);

public interface IActorContext
{
    ActorPrincipal GetRequiredActor();
}

public sealed class AccessDeniedException(string errorCode, string message) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}
