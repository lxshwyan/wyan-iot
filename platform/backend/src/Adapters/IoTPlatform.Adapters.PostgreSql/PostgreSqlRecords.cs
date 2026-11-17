using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

[SugarTable("product_profiles")]
internal sealed class ProductProfileRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "profile_key")]
    public Guid ProfileKey { get; set; }

    [SugarColumn(ColumnName = "tenant_id")]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "name")]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "manufacturer")]
    public string Manufacturer { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "model")]
    public string Model { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; }

    [SugarColumn(ColumnName = "published")]
    public bool Published { get; set; }

    [SugarColumn(ColumnName = "status")]
    public short Status { get; set; }

    [SugarColumn(ColumnName = "driver_id")]
    public string DriverId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "driver_version_range")]
    public string DriverVersionRange { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "transport_config_schema")]
    public string TransportConfigSchema { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "device_config_schema")]
    public string DeviceConfigSchema { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "properties_json")]
    public string PropertiesJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "functions_json")]
    public string FunctionsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "events_json")]
    public string EventsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "widget_hints", IsNullable = true)]
    public string? WidgetHints { get; set; }

    [SugarColumn(ColumnName = "platform_contract_range")]
    public string PlatformContractRange { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "checksum", IsNullable = true)]
    public string? Checksum { get; set; }

    [SugarColumn(ColumnName = "published_at", IsNullable = true)]
    public DateTimeOffset? PublishedAt { get; set; }

    [SugarColumn(ColumnName = "revision")]
    public long Revision { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[SugarTable("product_templates")]
internal sealed class ProductTemplateRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "tenant_id")]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "name")]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "category")]
    public string Category { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "description")]
    public string Description { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "driver_id")]
    public string DriverId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "driver_version_range")]
    public string DriverVersionRange { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "transport_config_schema")]
    public string TransportConfigSchema { get; set; } = "{}";

    [SugarColumn(ColumnName = "device_config_schema")]
    public string DeviceConfigSchema { get; set; } = "{}";

    [SugarColumn(ColumnName = "properties_json")]
    public string PropertiesJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "functions_json")]
    public string FunctionsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "events_json")]
    public string EventsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "widget_hints", IsNullable = true)]
    public string? WidgetHints { get; set; }

    [SugarColumn(ColumnName = "platform_contract_range")]
    public string PlatformContractRange { get; set; } = "1.x";

    [SugarColumn(ColumnName = "revision")]
    public long Revision { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [SugarColumn(ColumnName = "updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }
}

[SugarTable("devices")]
internal sealed class DeviceRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "tenant_id")]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "product_profile_id")]
    public Guid ProductProfileId { get; set; }

    [SugarColumn(ColumnName = "parent_device_id", IsNullable = true)]
    public Guid? ParentDeviceId { get; set; }

    [SugarColumn(ColumnName = "name")]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "external_id")]
    public string ExternalId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "kind")]
    public short Kind { get; set; }

    [SugarColumn(ColumnName = "lifecycle_status")]
    public short LifecycleStatus { get; set; }

    [SugarColumn(ColumnName = "connection_mode")]
    public short ConnectionMode { get; set; }

    [SugarColumn(ColumnName = "transport_config")]
    public string TransportConfig { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "device_config")]
    public string DeviceConfig { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "revision")]
    public long Revision { get; set; }

    [SugarColumn(ColumnName = "activated_at", IsNullable = true)]
    public DateTimeOffset? ActivatedAt { get; set; }

    [SugarColumn(ColumnName = "decommissioned_at", IsNullable = true)]
    public DateTimeOffset? DecommissionedAt { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[SugarTable("device_credentials")]
internal sealed class DeviceCredentialRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "tenant_id")]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "device_id")]
    public Guid DeviceId { get; set; }

    [SugarColumn(ColumnName = "type")]
    public short Type { get; set; }

    [SugarColumn(ColumnName = "key_id")]
    public string KeyId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "secret_hash")]
    public string SecretHash { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "fingerprint")]
    public string Fingerprint { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status")]
    public short Status { get; set; }

    [SugarColumn(ColumnName = "expires_at", IsNullable = true)]
    public DateTimeOffset? ExpiresAt { get; set; }

    [SugarColumn(ColumnName = "revoked_at", IsNullable = true)]
    public DateTimeOffset? RevokedAt { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[SugarTable("device_connection_states")]
internal sealed class DeviceConnectionStateRecord
{
    [SugarColumn(ColumnName = "tenant_id", IsPrimaryKey = true)]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "device_id", IsPrimaryKey = true)]
    public Guid DeviceId { get; set; }

    [SugarColumn(ColumnName = "connectivity")]
    public short Connectivity { get; set; }

    [SugarColumn(ColumnName = "session_id", IsNullable = true)]
    public string? SessionId { get; set; }

    [SugarColumn(ColumnName = "last_seen_at", IsNullable = true)]
    public DateTimeOffset? LastSeenAt { get; set; }

    [SugarColumn(ColumnName = "updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }

    [SugarColumn(ColumnName = "version")]
    public long Version { get; set; }
}

[SugarTable("tenants")]
internal sealed class TenantRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "name")]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status")]
    public short Status { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[SugarTable("tenant_memberships")]
internal sealed class TenantMembershipRecord
{
    [SugarColumn(ColumnName = "tenant_id", IsPrimaryKey = true)]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "subject_id", IsPrimaryKey = true)]
    public string SubjectId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "role")]
    public short Role { get; set; }

    [SugarColumn(ColumnName = "active")]
    public bool Active { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[SugarTable("resource_grants")]
internal sealed class ResourceGrantRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "tenant_id")]
    public Guid TenantId { get; set; }

    [SugarColumn(ColumnName = "subject_id")]
    public string SubjectId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "resource_type")]
    public string ResourceType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "resource_id", IsNullable = true)]
    public Guid? ResourceId { get; set; }

    [SugarColumn(ColumnName = "action")]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "effect")]
    public short Effect { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

[SugarTable("audit_events")]
internal sealed class AuditEventRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)]
    public Guid Id { get; set; }

    [SugarColumn(ColumnName = "tenant_id", IsNullable = true)]
    public Guid? TenantId { get; set; }

    [SugarColumn(ColumnName = "actor_subject_id")]
    public string ActorSubjectId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "action")]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "resource_type")]
    public string ResourceType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "resource_id", IsNullable = true)]
    public Guid? ResourceId { get; set; }

    [SugarColumn(ColumnName = "outcome")]
    public short Outcome { get; set; }

    [SugarColumn(ColumnName = "trace_id")]
    public string TraceId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_ip", IsNullable = true)]
    public string? SourceIp { get; set; }

    [SugarColumn(ColumnName = "summary", IsNullable = true)]
    public string? Summary { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTimeOffset OccurredAt { get; set; }
}
