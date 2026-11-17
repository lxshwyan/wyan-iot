using System.Security.Claims;
using IoTPlatform.BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace IoTPlatform.Adapters.Identity;

internal sealed class HttpActorContext(
    IHttpContextAccessor httpContextAccessor,
    IOptions<PlatformIdentityOptions> options) : IActorContext
{
    public ActorPrincipal GetRequiredActor()
    {
        var principal = httpContextAccessor.HttpContext?.User;
        var subject = principal?.FindFirstValue("sub")
            ?? principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new AccessDeniedException("identity.subject_required", "登录主体标识缺失。");
        }

        var developmentAdmin = principal?.Identity?.AuthenticationType == DevelopmentAuthenticationHandler.SchemeName
            && string.Equals(principal.FindFirstValue("iot_platform_admin"), "true", StringComparison.Ordinal);
        var configuredAdmin = options.Value.BootstrapPlatformAdministrators.Contains(
            subject,
            StringComparer.Ordinal);
        return new ActorPrincipal(
            subject,
            principal?.Identity?.Name,
            developmentAdmin || configuredAdmin);
    }
}
