using System.Reflection;
using IoTPlatform.Adapters.Identity;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace IoTPlatform.WebApi;

internal static class PlatformHealthEndpoints
{
    public static IEndpointRouteBuilder MapPlatformHealth(this IEndpointRouteBuilder endpoints)
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";

        endpoints.MapGet("/health", () => Results.Ok(new
        {
            status = "Healthy",
            service = "IoTPlatform.WebApi",
            version,
        })).AllowAnonymous().ExcludeFromDescription();

        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
        }).AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready").AllowAnonymous();

        endpoints.MapGet("/api/v1/configuration/public", (
            IOptions<PlatformIdentityOptions> identity, IConfiguration configuration) => Results.Ok(new
            {
                runtime = new
                {
                    persistenceProvider = configuration["Persistence:Provider"] ?? "InMemory",
                    simulatedDeviceReplies = string.Equals(configuration["Commands:Transport"], "Simulator", StringComparison.OrdinalIgnoreCase),
                    centralCommandWorkerEnabled = configuration.GetValue("Workers:Enabled", true) && configuration.GetValue("Workers:CommandsEnabled", false),
                },
                identityProvider = identity.Value.Provider,
                authority = string.Equals(identity.Value.Provider, "Casdoor", StringComparison.OrdinalIgnoreCase)
                    ? identity.Value.Authority.TrimEnd('/')
                    : null,
                clientId = string.Equals(identity.Value.Provider, "Casdoor", StringComparison.OrdinalIgnoreCase)
                    ? identity.Value.Audience
                    : null,
                metadataUrl = string.Equals(identity.Value.Provider, "Casdoor", StringComparison.OrdinalIgnoreCase)
                    ? identity.Value.MetadataAddress
                    : null,
                scope = identity.Value.ConsoleScope,
            }))
            .AllowAnonymous()
            .WithName("GetPublicPlatformConfiguration")
            .WithTags("Platform");

        return endpoints;
    }
}
