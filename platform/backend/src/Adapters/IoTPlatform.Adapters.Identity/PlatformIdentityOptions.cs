namespace IoTPlatform.Adapters.Identity;

public sealed class PlatformIdentityOptions
{
    public const string SectionName = "Identity";

    public string Provider { get; init; } = "Development";

    public string Authority { get; init; } = string.Empty;

    public string Audience { get; init; } = string.Empty;

    public string ApplicationName { get; init; } = string.Empty;

    public string MetadataAddress => Authority.TrimEnd('/') + "/.well-known/"
        + (string.IsNullOrWhiteSpace(ApplicationName) ? string.Empty : Uri.EscapeDataString(ApplicationName.Trim()) + "/")
        + "openid-configuration";

    public bool RequireHttpsMetadata { get; init; } = true;

    public string ConsoleScope { get; init; } = "openid profile email";

    public string DevelopmentSubject { get; init; } = "development-admin";

    public string[] BootstrapPlatformAdministrators { get; init; } = [];
}
