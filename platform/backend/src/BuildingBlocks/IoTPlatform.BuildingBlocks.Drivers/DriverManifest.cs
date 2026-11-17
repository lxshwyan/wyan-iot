using System.Text.RegularExpressions;

namespace IoTPlatform.BuildingBlocks.Drivers;

public enum DriverIsolationMode
{
    InProcess,
    Process,
    Container
}

public sealed record DriverResourceLimits(
    int MaxInstances,
    int MaxConcurrentOperations,
    int OperationTimeoutMilliseconds,
    int PushBufferCapacity)
{
    public static DriverResourceLimits Default { get; } = new(1_000, 8, 10_000, 4_096);

    public void Validate()
    {
        if (MaxInstances is < 1 or > 100_000)
            throw new DriverContractException("driver.manifest.invalid_limits", "MaxInstances must be between 1 and 100,000.");
        if (MaxConcurrentOperations is < 1 or > 1_024)
            throw new DriverContractException("driver.manifest.invalid_limits", "MaxConcurrentOperations must be between 1 and 1,024.");
        if (OperationTimeoutMilliseconds is < 100 or > 600_000)
            throw new DriverContractException("driver.manifest.invalid_limits", "Operation timeout must be between 100 ms and 10 minutes.");
        if (PushBufferCapacity is < 1 or > 1_000_000)
            throw new DriverContractException("driver.manifest.invalid_limits", "Push buffer capacity must be between 1 and 1,000,000.");
    }
}

public static class DriverCertificationLevels
{
    public const string Configuration = "configuration";
    public const string ProtocolFixture = "protocol-fixture";
    public const string Hardware = "hardware";
}

public sealed record DriverCertification(
    string Level,
    DateTimeOffset VerifiedAt,
    string EvidenceReference,
    IReadOnlyList<string> VerifiedScenarios,
    IReadOnlyList<string> PendingScenarios)
{
    public void Validate()
    {
        if (Level is not (DriverCertificationLevels.Configuration or DriverCertificationLevels.ProtocolFixture or DriverCertificationLevels.Hardware))
            throw new DriverContractException("driver.manifest.invalid_certification", "Certification level must be configuration, protocol-fixture or hardware.");
        if (VerifiedAt == default || VerifiedAt > DateTimeOffset.UtcNow.AddMinutes(5))
            throw new DriverContractException("driver.manifest.invalid_certification", "Certification verifiedAt must be a valid past timestamp.");
        if (string.IsNullOrWhiteSpace(EvidenceReference) || VerifiedScenarios.Count == 0)
            throw new DriverContractException("driver.manifest.invalid_certification", "Certification evidence reference and verified scenarios are required.");
    }
}

public sealed record DriverManifest(
    string DriverId,
    string Version,
    string PlatformContractRange,
    string Protocol,
    string Vendor,
    IReadOnlyList<string> Models,
    IReadOnlySet<string> Capabilities,
    IReadOnlySet<string> TransportTypes,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    DriverIsolationMode IsolationMode,
    DriverResourceLimits ResourceLimits,
    string EntryPoint,
    string? Checksum,
    string? Signature,
    string License,
    string Support,
    DriverCertification? Certification = null)
{
    private static readonly Regex IdentifierPattern = new("^[a-z0-9][a-z0-9._-]{2,127}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SemVerPattern = new("^[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Pattern = new("^[a-fA-F0-9]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public void Validate()
    {
        if (!IdentifierPattern.IsMatch(DriverId))
            throw new DriverContractException("driver.manifest.invalid_id", "DriverId must be a lower-case stable identifier.");
        if (!SemVerPattern.IsMatch(Version))
            throw new DriverContractException("driver.manifest.invalid_version", "Version must be semantic version text.");
        if (string.IsNullOrWhiteSpace(PlatformContractRange))
            throw new DriverContractException("driver.manifest.invalid_contract_range", "PlatformContractRange is required.");
        if (string.IsNullOrWhiteSpace(Protocol) || string.IsNullOrWhiteSpace(Vendor))
            throw new DriverContractException("driver.manifest.invalid_metadata", "Protocol and Vendor are required.");
        if (Capabilities.Count == 0 || TransportTypes.Count == 0)
            throw new DriverContractException("driver.manifest.invalid_capabilities", "At least one capability and transport type are required.");
        if (string.IsNullOrWhiteSpace(EntryPoint) || string.IsNullOrWhiteSpace(License) || string.IsNullOrWhiteSpace(Support))
            throw new DriverContractException("driver.manifest.invalid_metadata", "EntryPoint, License and Support are required.");
        if (Checksum is not null && !Sha256Pattern.IsMatch(Checksum))
            throw new DriverContractException("driver.manifest.invalid_checksum", "Checksum must be a SHA-256 hexadecimal value.");
        ResourceLimits.Validate();
        Certification?.Validate();
    }
}

public static class DriverCapabilities
{
    public const string Poll = "poll";
    public const string Push = "push";
    public const string Discover = "discover";
    public const string Write = "write";
    public const string Command = "command";
    public const string GatewayChildren = "gateway-children";
}

public sealed class DriverContractException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
