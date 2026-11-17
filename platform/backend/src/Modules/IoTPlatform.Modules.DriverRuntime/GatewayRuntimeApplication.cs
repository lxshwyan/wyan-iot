namespace IoTPlatform.Modules.DriverRuntime;

public sealed record GatewayDriverManifestReport(
    string DriverId,
    string Version,
    string Protocol,
    string Vendor,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> TransportTypes,
    IReadOnlyList<string>? Models = null,
    string PlatformContractRange = "*",
    string TransportConfigSchema = "{}",
    string DeviceConfigSchema = "{}",
    string IsolationMode = "Unknown",
    GatewayDriverResourceLimitsReport? ResourceLimits = null,
    string? License = null,
    string? Support = null,
    GatewayDriverCertificationReport? Certification = null);

public sealed record GatewayDriverCertificationReport(
    string Level,
    DateTimeOffset VerifiedAt,
    string EvidenceReference,
    IReadOnlyList<string> VerifiedScenarios,
    IReadOnlyList<string> PendingScenarios);

public sealed record GatewayDriverResourceLimitsReport(
    int MaxInstances,
    int MaxConcurrentOperations,
    int OperationTimeoutMilliseconds,
    int PushBufferCapacity);

public sealed record GatewayDriverInstanceReport(
    Guid InstanceId,
    Guid DeviceId,
    string DriverId,
    string DriverVersion,
    string State,
    long Operations,
    long Failures,
    long Timeouts,
    long DroppedPushMessages,
    int ActiveOperations,
    DateTimeOffset StartedAt,
    string? LastError);

public sealed record GatewayHostMetrics(
    string HostName,
    string OperatingSystem,
    string OsArchitecture,
    string ProcessArchitecture,
    int ProcessId,
    int ProcessorCount,
    double CpuLoadPercent,
    long WorkingSetBytes,
    long ManagedMemoryBytes,
    long? DiskTotalBytes,
    long? DiskFreeBytes,
    long UptimeSeconds,
    int UtcOffsetMinutes,
    double ReportStoreLatencyMilliseconds);

public sealed record GatewayRuntimeReport(
    string GatewayId,
    DateTimeOffset StartedAt,
    DateTimeOffset HeartbeatAt,
    IReadOnlyList<GatewayDriverManifestReport> Manifests,
    IReadOnlyList<GatewayDriverInstanceReport> Instances,
    GatewayHostMetrics? Host = null, bool DriverUpdatesEnabled = false, IReadOnlyList<Guid>? DriverUpdateTenantIds = null, GatewayEdgeReport? Edge = null)
{
    public bool MessagingEnabled { get; init; }
}

public sealed record GatewayEdgeDeviceReport(Guid TenantId, Guid DeviceId, int Pending, int Quarantined,
    int Expired, long PayloadBytes, DateTimeOffset? OldestAt, string? LastError, long Rejected = 0);
public sealed record GatewayEdgeReport(IReadOnlyList<GatewayEdgeDeviceReport> Devices,
    DateTimeOffset? ConfigurationConfirmedAt, bool UsingCachedConfiguration, long MaximumPayloadBytes,
    int MaximumMessages, int RetentionHours, long DiskBytes, long? DiskFreeBytes);
public sealed record EdgeBufferAction(string GatewayId, Guid DeviceId, string Action,
    string ActorSubjectId, DateTimeOffset ExpiresAt, int? Affected = null, string? Error = null);

public interface IGatewayRuntimeStore
{
    ValueTask UpsertAsync(
        GatewayRuntimeReport report,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<GatewayRuntimeReport>> ListActiveAsync(
        DateTimeOffset heartbeatSince,
        CancellationToken cancellationToken = default);
}

public static class DriverVersionRange
{
    public static bool Matches(string version, string range)
    {
        var normalized = range.Trim();
        if (normalized is "*" or "") return true;
        if (!Version.TryParse(version.Split('-', '+')[0], out var parsed)) return false;
        if (normalized.EndsWith(".x", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".*", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(normalized[..^2], out var major) && parsed.Major == major;
        if (Version.TryParse(normalized, out var exact)) return parsed == exact;
        if (normalized.StartsWith('[') && normalized.EndsWith(')'))
        {
            var values = normalized[1..^1].Split(',', StringSplitOptions.TrimEntries);
            return values.Length == 2 && Version.TryParse(values[0], out var minimum)
                && Version.TryParse(values[1], out var maximum) && parsed >= minimum && parsed < maximum;
        }

        return false;
    }
}
