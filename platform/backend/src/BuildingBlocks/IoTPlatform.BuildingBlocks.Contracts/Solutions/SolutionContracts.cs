namespace IoTPlatform.BuildingBlocks.Contracts.Solutions;

public sealed record SolutionPackageSummaryResponse(
    string PackageId,
    string Version,
    string Name,
    string Category,
    string Description,
    int ProductCount,
    int GroupCount,
    string? InstallationStatus,
    DateTimeOffset? InstalledAt,
    string Source,
    string Kind,
    IReadOnlyList<string> AvailableVersions,
    IReadOnlyList<string> InstalledVersions,
    bool UpgradeAvailable,
    string? InstalledVersion);

public sealed record SolutionDriverCheckResponse(
    string DriverId,
    string Status,
    IReadOnlyList<string> InstalledVersions);

public sealed record SolutionPlanResourceResponse(
    string StepId,
    string ResourceType,
    string Name,
    string Operation,
    string Reason);

public sealed record SolutionTaskResponse(
    string TaskId,
    string Title,
    string Description,
    string Route);

public sealed record SolutionPackagePlanResponse(
    string PackageId,
    string Version,
    string Name,
    string Description,
    string? InstallationStatus,
    bool Installable,
    bool PreservesExistingDashboard,
    bool IsUpgrade,
    string? UpgradeFromVersion,
    string Source,
    string Kind,
    IReadOnlyList<SolutionDriverCheckResponse> Drivers,
    IReadOnlyList<SolutionPlanResourceResponse> Resources,
    IReadOnlyList<SolutionTaskResponse> NextTasks);

public sealed record SolutionInstalledResourceResponse(
    string StepId,
    string ResourceType,
    Guid ResourceId,
    string Name);

public sealed record SolutionInstallationResponse(
    Guid Id,
    Guid TenantId,
    string PackageId,
    string PackageVersion,
    string PackageName,
    string? UpgradedFromVersion,
    string Status,
    IReadOnlyList<SolutionInstalledResourceResponse> Resources,
    string? LastError,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<SolutionTaskResponse> NextTasks);
