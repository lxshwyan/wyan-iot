namespace IoTPlatform.BuildingBlocks.Contracts.Products;

public sealed record CreateProductProfileRequest(
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model,
    string DriverId = "unassigned",
    string DriverVersionRange = "*",
    string TransportConfigSchema = "{}",
    string DeviceConfigSchema = "{}",
    IReadOnlyList<PointDefinitionDto>? Properties = null,
    IReadOnlyList<FunctionDefinitionDto>? Functions = null,
    IReadOnlyList<EventDefinitionDto>? Events = null,
    string? WidgetHints = null,
    string PlatformContractRange = "1.x");

public sealed record ProductProfileResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model,
    int Version,
    bool Published,
    DateTimeOffset CreatedAt);
