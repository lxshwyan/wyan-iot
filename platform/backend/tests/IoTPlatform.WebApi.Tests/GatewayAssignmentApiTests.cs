using System.Net;
using System.Net.Http.Json;
using IoTPlatform.BuildingBlocks.Contracts.Devices;
using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using IoTPlatform.Modules.DriverRuntime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class GatewayAssignmentApiTests(SimulatorApiFactory original) : IClassFixture<SimulatorApiFactory>
{
    [Fact]
    public async Task Device_requires_authorized_gateway_before_activation_and_member_cannot_grant_gateway_scope()
    {
        await using var factory = original.WithWebHostBuilder(builder => builder.UseSetting("Gateway:EnforceOwnership", "true"));
        using var client = factory.CreateClient();
        var tenantResponse = await client.PostAsJsonAsync("/api/v1/tenants/", new CreateTenantRequest("Gateway-" + Guid.NewGuid().ToString("N"), null));
        var tenant = (await tenantResponse.Content.ReadFromJsonAsync<TenantResponse>())!;
        var productResponse = await client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(tenant.Id, "Device", "Test", Guid.NewGuid().ToString("N"), DriverId: "simulator"));
        var product = (await productResponse.Content.ReadFromJsonAsync<ProfileVersionResponse>())!;
        (await client.PostAsJsonAsync($"/api/v1/products/{product.Id}/publish?tenantId={tenant.Id}", new PublishProfileRequest(product.Revision))).EnsureSuccessStatusCode();
        var response = await client.PostAsJsonAsync("/api/v1/devices/", new CreateDeviceRequest(tenant.Id, product.Id, null, "Device", Guid.NewGuid().ToString("N"), ConnectionMode: "DriverManaged"));
        var device = (await response.Content.ReadFromJsonAsync<DeviceResponse>())!; var now = DateTimeOffset.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>().UpsertAsync(new GatewayRuntimeReport("assigned-test-gateway", now, now,
                [new GatewayDriverManifestReport("simulator", "1.0.0", "test", "test", ["poll"], ["virtual"])], []));
        var activate = $"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(activate, new DeviceRevisionRequest(device.Revision))).StatusCode);
        var path = $"/api/v1/devices/{device.Id}/gateway/?tenantId={tenant.Id}";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, new { gatewayId = "assigned-test-gateway", expectedRevision = 0 })).StatusCode);
        var subject = "gateway-operator-" + Guid.NewGuid().ToString("N");
        using (var identity = new HttpRequestMessage(HttpMethod.Get, "/api/v1/tenants/")) { identity.Headers.Add("X-Actor-Id", subject); (await client.SendAsync(identity)).EnsureSuccessStatusCode(); }
        (await client.PutAsJsonAsync($"/api/v1/tenants/{tenant.Id}/members/{subject}", new UpsertTenantMembershipRequest("Operator"))).EnsureSuccessStatusCode();
        using (var unauthorized = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new { gatewayId = "assigned-test-gateway", expectedRevision = 0, authorizeGateway = true }) })
        { unauthorized.Headers.Add("X-Actor-Id", subject); Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(unauthorized)).StatusCode); }
        (await client.PutAsJsonAsync(path, new { gatewayId = "assigned-test-gateway", expectedRevision = 0, authorizeGateway = true })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(activate, new DeviceRevisionRequest(device.Revision))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, new { gatewayId = "assigned-test-gateway", expectedRevision = 0 })).StatusCode);
    }
}
