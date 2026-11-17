using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class CasdoorIdentityTests
{
    [Fact]
    public async Task Account_reports_effective_server_permissions_without_requiring_organization_setup()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var admin = factory.CreateClient();
        var account = await admin.GetFromJsonAsync<JsonElement>("/api/v1/account");
        Assert.True(account.GetProperty("platformAdministrator").GetBoolean());
        using var ordinary = factory.CreateClient();
        ordinary.DefaultRequestHeaders.Add("X-Actor-Id", "newly-signed-in-account");
        account = await ordinary.GetFromJsonAsync<JsonElement>("/api/v1/account");
        Assert.False(account.GetProperty("platformAdministrator").GetBoolean());
        Assert.Equal("newly-signed-in-account", account.GetProperty("subjectId").GetString());
        Assert.Empty((await ordinary.GetFromJsonAsync<JsonElement>("/api/v1/tenants/")).EnumerateArray());
    }

    [Fact]
    public async Task Casdoor_uses_application_discovery_and_validates_signature_issuer_audience_and_lifetime()
    {
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "isolated-oidc-test-key" };
        var publicKey = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = signingKey.KeyId };
        const string issuer = "https://identity.example.test";
        const string audience = "dedicated-iot-public-client";
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Identity:Provider", "Casdoor");
            builder.UseSetting("Identity:Authority", issuer);
            builder.UseSetting("Identity:ApplicationName", "app-wyan-iot");
            builder.UseSetting("Identity:Audience", audience);
            builder.UseSetting("Identity:BootstrapPlatformAdministrators:0", "configured-admin");
            builder.ConfigureServices(services => services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
                metadata.SigningKeys.Add(publicKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            }));
        });
        using var client = factory.CreateClient();
        var configuration = await client.GetFromJsonAsync<JsonElement>("/api/v1/configuration/public");
        Assert.Equal(issuer + "/.well-known/app-wyan-iot/openid-configuration", configuration.GetProperty("metadataUrl").GetString());
        Assert.Equal(audience, configuration.GetProperty("clientId").GetString());
        Assert.Equal(issuer, configuration.GetProperty("authority").GetString());
        var jwtOptions = factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.Equal(configuration.GetProperty("metadataUrl").GetString(), jwtOptions.MetadataAddress);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/account")).StatusCode);

        string Token(string subject, string tokenIssuer = issuer, string tokenAudience = audience, bool expired = false, RsaSecurityKey? key = null) =>
            new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(tokenIssuer, tokenAudience,
                [new Claim("sub", subject), new Claim("name", "微言账号"), new Claim("roles", "platform.admin")],
                DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddMinutes(expired ? -10 : 10), new SigningCredentials(key ?? signingKey, SecurityAlgorithms.RsaSha256)));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("configured-admin"));
        var account = await client.GetFromJsonAsync<JsonElement>("/api/v1/account");
        Assert.True(account.GetProperty("platformAdministrator").GetBoolean());
        Assert.Equal("微言账号", account.GetProperty("displayName").GetString());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("ordinary-member"));
        account = await client.GetFromJsonAsync<JsonElement>("/api/v1/account");
        Assert.False(account.GetProperty("platformAdministrator").GetBoolean());
        foreach (var invalid in new[] { Token("configured-admin", tokenAudience: "another-application"), Token("configured-admin", tokenIssuer: "https://other.example.test"), Token("configured-admin", expired: true) })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", invalid);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/account")).StatusCode);
        }
        using var wrongRsa = RSA.Create(2048);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("configured-admin", key: new RsaSecurityKey(wrongRsa) { KeyId = signingKey.KeyId }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/account")).StatusCode);
    }
}
