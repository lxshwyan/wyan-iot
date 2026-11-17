namespace IoTPlatform.BuildingBlocks.Contracts.Tenancy;

public sealed record CreateTenantRequest(string Name, string? OwnerSubjectId);

public sealed record TenantResponse(
    Guid Id,
    string Name,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record UpsertTenantMembershipRequest(string Role, bool Active = true);

public sealed record TenantMembershipResponse(
    Guid TenantId,
    string SubjectId,
    string Role,
    bool Active,
    DateTimeOffset CreatedAt);

public sealed record IdentityDirectoryEntryResponse(
    string SubjectId,
    string DisplayName,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt);

public sealed record AccessActionResponse(
    string Action,
    string Name,
    string Category,
    string Description,
    IReadOnlyList<string> ResourceTypes);

public sealed record AccessResourceTypeResponse(
    string ResourceType,
    string Name,
    bool SupportsSpecificResources);

public sealed record AccessResourceResponse(
    string ResourceType,
    Guid Id,
    string Name,
    string? Description);

public sealed record AccessCatalogResponse(
    IReadOnlyList<AccessActionResponse> Actions,
    IReadOnlyList<AccessResourceTypeResponse> ResourceTypes,
    IReadOnlyList<AccessResourceResponse> Resources);

public sealed record CreateResourceGrantRequest(
    string SubjectId,
    string ResourceType,
    Guid? ResourceId,
    string Action,
    string Effect);

public sealed record ResourceGrantResponse(
    Guid Id,
    Guid TenantId,
    string SubjectId,
    string ResourceType,
    Guid? ResourceId,
    string Action,
    string Effect,
    DateTimeOffset CreatedAt);

public sealed record AuditEventResponse(
    Guid Id,
    Guid? TenantId,
    string ActorSubjectId,
    string Action,
    string ResourceType,
    Guid? ResourceId,
    string Outcome,
    string TraceId,
    string? SourceIp,
    string? Summary,
    DateTimeOffset OccurredAt);
