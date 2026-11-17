using IoTPlatform.BuildingBlocks.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace IoTPlatform.Adapters.Identity;

public static class IdentityServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformIdentity(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var options = configuration.GetSection(PlatformIdentityOptions.SectionName)
            .Get<PlatformIdentityOptions>() ?? new PlatformIdentityOptions();
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));
        services.AddHttpContextAccessor();
        services.AddScoped<IActorContext, HttpActorContext>();

        if (string.Equals(options.Provider, "Development", StringComparison.OrdinalIgnoreCase))
        {
            if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
            {
                throw new InvalidOperationException("Development 身份提供者只能用于 Development/Testing 环境。");
            }

            services.AddAuthentication(DevelopmentAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DevelopmentAuthenticationHandler>(
                    DevelopmentAuthenticationHandler.SchemeName,
                    _ => { });
        }
        else if (string.Equals(options.Provider, "Casdoor", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority)
                || authority.Scheme is not ("https" or "http")
                || !string.IsNullOrEmpty(authority.UserInfo) || !string.IsNullOrEmpty(authority.Query) || !string.IsNullOrEmpty(authority.Fragment)
                || (options.RequireHttpsMetadata && authority.Scheme != "https")
                || string.IsNullOrWhiteSpace(options.Audience))
            {
                throw new InvalidOperationException("Casdoor 需要有效的 Identity:Authority 和 Identity:Audience。");
            }

            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(jwt =>
                {
                    jwt.Authority = options.Authority.TrimEnd('/');
                    jwt.MetadataAddress = options.MetadataAddress;
                    jwt.Audience = options.Audience;
                    jwt.RequireHttpsMetadata = options.RequireHttpsMetadata;
                    jwt.MapInboundClaims = false;
                    jwt.IncludeErrorDetails = environment.IsDevelopment();
                    jwt.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        NameClaimType = "name",
                        RoleClaimType = "roles",
                    };
                    jwt.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = context =>
                        {
                            var accessToken = context.Request.Query["access_token"];
                            if (!string.IsNullOrWhiteSpace(accessToken)
                                && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                            {
                                context.Token = accessToken;
                            }
                            return Task.CompletedTask;
                        },
                    };
                });
        }
        else
        {
            throw new InvalidOperationException($"不支持 Identity:Provider={options.Provider}。");
        }

        services.AddAuthorizationBuilder().SetFallbackPolicy(
            new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services;
    }
}
