using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.WebApi;

internal sealed class BackgroundActorResolver(IConfiguration configuration, IHostEnvironment environment)
{
    public ActorPrincipal Resolve(string subject)
    {
        var administrators = configuration.GetSection("Identity:BootstrapPlatformAdministrators").Get<string[]>() ?? [];
        var development = environment.IsDevelopment() && configuration["Identity:Provider"] == "Development"
            && subject == (configuration["Identity:DevelopmentSubject"] ?? "development-admin");
        return new(subject, subject, development || administrators.Contains(subject, StringComparer.Ordinal));
    }
}
