using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Contracts.Products;

public sealed record PointDefinitionDto(
    string PointId,
    string Name,
    string DataType,
    string AccessMode,
    string? Unit = null,
    int? Precision = null,
    double Scale = 1,
    double Offset = 0,
    double? Minimum = null,
    double? Maximum = null,
    IReadOnlyDictionary<string, string>? EnumMap = null,
    string SamplingMode = "None",
    int? SamplingIntervalMilliseconds = null,
    double? Deadband = null,
    string QualityPolicy = "accept",
    string Sensitivity = "Internal",
    string? Address = null,
    int Length = 0);

public sealed record EventDefinitionDto(
    string EventType,
    string Name,
    string PayloadSchema,
    string Sensitivity = "Internal");

public sealed record FunctionDefinitionDto(
    string FunctionId,
    string Name,
    string InputSchema,
    string RiskLevel,
    string MutualExclusionScope,
    int TimeoutMilliseconds,
    string OfflinePolicy,
    bool Idempotent,
    bool Retryable,
    string SuccessCriterion,
    string? ReadbackExpression = null);

public sealed record ReplaceProfileDefinitionRequest(
    long ExpectedRevision,
    string Name,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinitionDto> Properties,
    IReadOnlyList<FunctionDefinitionDto> Functions,
    IReadOnlyList<EventDefinitionDto> Events,
    string? WidgetHints,
    string PlatformContractRange,
    string? Manufacturer = null,
    string? Model = null);

public sealed record PublishProfileRequest(
    long ExpectedRevision,
    bool AllowBreakingChanges = false);

public sealed record ProfileVersionResponse(
    Guid Id,
    Guid ProfileKey,
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model,
    int Version,
    string Status,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinitionDto> Properties,
    IReadOnlyList<FunctionDefinitionDto> Functions,
    IReadOnlyList<EventDefinitionDto> Events,
    string? WidgetHints,
    string PlatformContractRange,
    string? Checksum,
    DateTimeOffset? PublishedAt,
    long Revision,
    DateTimeOffset CreatedAt);

public sealed record ProfileCompatibilityIssueDto(string Code, string Path, string Message);

public sealed record ProfileCompatibilityResponse(
    bool BackwardCompatible,
    IReadOnlyList<ProfileCompatibilityIssueDto> Issues);

public sealed record ProfileExportDocument(
    string SchemaVersion,
    ProfileVersionResponse Profile);

public sealed record ImportProfileRequest(ProfileExportDocument Document);

public sealed record ImportAliyunTslRequest(
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model,
    JsonElement Tsl,
    string DriverId = "unassigned",
    string DriverVersionRange = "*");

public sealed record ProductTemplateSummary(
    string TemplateId,
    string Name,
    string Category,
    string Description,
    string DriverId,
    int PropertyCount,
    int FunctionCount,
    int EventCount,
    string Source = "BuiltIn",
    bool Editable = false,
    long? Revision = null,
    DateTimeOffset? UpdatedAt = null);

public sealed record ProductTemplateResponse(
    string TemplateId,
    Guid? Id,
    Guid? TenantId,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinitionDto> Properties,
    IReadOnlyList<FunctionDefinitionDto> Functions,
    IReadOnlyList<EventDefinitionDto> Events,
    string? WidgetHints,
    string PlatformContractRange,
    string Source,
    bool Editable,
    long? Revision,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt);

public sealed record CreateProductTemplateRequest(
    Guid TenantId,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinitionDto> Properties,
    IReadOnlyList<FunctionDefinitionDto> Functions,
    IReadOnlyList<EventDefinitionDto> Events,
    string? WidgetHints,
    string PlatformContractRange);

public sealed record ReplaceProductTemplateRequest(
    Guid TenantId,
    long ExpectedRevision,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinitionDto> Properties,
    IReadOnlyList<FunctionDefinitionDto> Functions,
    IReadOnlyList<EventDefinitionDto> Events,
    string? WidgetHints,
    string PlatformContractRange);

public sealed record CreateProductFromTemplateRequest(
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model);
