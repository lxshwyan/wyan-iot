namespace IoTPlatform.Modules.Maintenance;

public sealed record RolloutPolicy(string VersionPointId, int WaveSize = 10, int CanarySize = 1,
    bool PauseAfterCanary = true, int StopAfterFailures = 1, int FailurePercent = 20,
    int CommandTimeoutSeconds = 120, int VerificationTimeoutSeconds = 600);
public sealed record RolloutTarget(Guid DeviceId, string Status = "Pending", Guid? CommandId = null, DateTimeOffset? StartedAt = null,
    DateTimeOffset? VerificationDeadline = null, string? ActualVersion = null, string? Detail = null, int Attempt = 1);
public sealed record MaintenanceRollout(Guid TaskId, string Name, Guid FirmwarePackageId, string ExpectedVersion, string OwnerSubject,
    RolloutPolicy Policy, IReadOnlyList<RolloutTarget> Targets, DateTimeOffset StartedAt, bool CanaryCompleted = false,
    bool CanaryApproved = false, int FailureBaseline = 0, string? Reason = null);
