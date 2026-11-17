namespace IoTPlatform.BuildingBlocks.Contracts.Devices;

public sealed record CreateDeviceRequest(
    Guid TenantId,
    Guid ProductProfileId,
    Guid? ParentDeviceId,
    string Name,
    string ExternalId,
    string Kind = "Device",
    string TransportConfig = "{}",
    string DeviceConfig = "{}",
    string ConnectionMode = "PlatformAuthenticated", Guid? DiscoveryId = null);

public sealed record DeviceResponse(
    Guid Id,
    Guid TenantId,
    Guid ProductProfileId,
    Guid? ParentDeviceId,
    string Name,
    string ExternalId,
    DateTimeOffset CreatedAt,
    string Kind = "Device",
    string LifecycleStatus = "Provisioning",
    string TransportConfig = "{}",
    string DeviceConfig = "{}",
    long Revision = 1,
    DateTimeOffset? ActivatedAt = null,
    DateTimeOffset? DecommissionedAt = null,
    string ConnectionMode = "PlatformAuthenticated",
    string Connectivity = "Unknown",
    DateTimeOffset? LastSeenAt = null);

public sealed record DeviceRevisionRequest(long ExpectedRevision);

public sealed record ReplaceDeviceConfigurationRequest(
    long ExpectedRevision,
    string Name,
    string TransportConfig,
    string DeviceConfig,
    Guid? ProductProfileId = null);

public sealed record BindDeviceProfileRequest(long ExpectedRevision, Guid ProductProfileId);

public sealed record IssueDeviceCredentialRequest(
    string Type,
    string KeyId,
    DateTimeOffset? ExpiresAt);

public sealed record DeviceCredentialResponse(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    string Type,
    string KeyId,
    string Fingerprint,
    string Status,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset CreatedAt);

public sealed record IssuedDeviceCredentialResponse(
    DeviceCredentialResponse Credential,
    string Secret);

public sealed record DeviceConnectionStateResponse(
    Guid TenantId,
    Guid DeviceId,
    string Connectivity,
    string? SessionId,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset UpdatedAt,
    long Version);
