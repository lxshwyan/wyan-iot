using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class ConsoleWorkflowApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Device_search_is_complete_filtered_paged_and_tenant_scoped()
    {
        var (tenant, product) = await CreateProductAsync();
        using var scope = factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IDeviceStore>();
        for (var index = 1; index <= 250; index++)
            await store.AddAsync(Device.Create(Guid.NewGuid(), tenant.Id, product.Id, null, $"设备 {index:000}", $"env-{index:000}", DateTimeOffset.UtcNow));
        var page = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/search?tenantId={tenant.Id}&page=25&pageSize=10");
        Assert.Equal(250, page.GetProperty("total").GetInt32());
        Assert.Equal(10, page.GetProperty("items").GetArrayLength());
        var search = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/search?tenantId={tenant.Id}&search=ENV-250&pageSize=10");
        Assert.Equal(1, search.GetProperty("total").GetInt32());
        Assert.Equal("env-250", search.GetProperty("items")[0].GetProperty("externalId").GetString());
        var other = await _client.PostAsJsonAsync("/api/v1/tenants/", new CreateTenantRequest(Guid.NewGuid().ToString(), null));
        var otherTenant = await other.Content.ReadFromJsonAsync<TenantResponse>() ?? throw new InvalidOperationException();
        var isolated = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/search?tenantId={otherTenant.Id}&search=env-250");
        Assert.Equal(0, isolated.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"/api/v1/devices/search?tenantId={tenant.Id}&pageSize=10000")).StatusCode);
    }

    [Fact]
    public async Task Rule_preview_evaluates_but_never_creates_alarms_or_runs_commands()
    {
        var (tenant, product) = await CreateProductAsync();
        var device = Device.Create(Guid.NewGuid(), tenant.Id, product.Id, null, "温湿度", Guid.NewGuid().ToString(), DateTimeOffset.UtcNow);
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDeviceStore>().AddAsync(device);
        var response = await _client.PostAsJsonAsync("/api/v1/rules/", new
        {
            tenantId = tenant.Id,
            name = "持续高温",
            alarmType = "temperature.high",
            severity = "Warning",
            condition = new
            {
                deviceId = device.Id,
                pointId = "temperature",
                @operator = "GreaterThan",
                threshold = 30,
                requiredSamples = 2,
                durationSeconds = 10,
                recoveryThreshold = 28,
                matchMode = "All",
                additionalConditions = new[] { new { pointId = "humidity", @operator = "GreaterThan", threshold = 60 } }
            },
            cooldownSeconds = 60,
            maximumTriggersPerHour = 10
        });
        response.EnsureSuccessStatusCode();
        var rule = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = rule.GetProperty("id").GetGuid();
        var preview = await _client.PostAsJsonAsync($"/api/v1/rules/{id}/preview?tenantId={tenant.Id}", new { values = new { temperature = 31, humidity = 65 } });
        preview.EnsureSuccessStatusCode();
        var result = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(result.GetProperty("matches").GetBoolean());
        Assert.False(result.GetProperty("executesActions").GetBoolean());
        Assert.Equal(10, result.GetProperty("durationSeconds").GetInt32());
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAlarmStore>().ListAsync(tenant.Id, null, 100));
        (await _client.PostAsJsonAsync($"/api/v1/rules/{id}/publish?tenantId={tenant.Id}", new { })).EnsureSuccessStatusCode();
        var deprecated = await _client.PostAsJsonAsync($"/api/v1/rules/{id}/deprecate?tenantId={tenant.Id}", new { });
        deprecated.EnsureSuccessStatusCode();
        Assert.Equal("Deprecated", (await deprecated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        var restored = await _client.PostAsJsonAsync($"/api/v1/rules/{id}/rollback?tenantId={tenant.Id}", new { });
        restored.EnsureSuccessStatusCode();
        var restoredRule = await restored.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, restoredRule.GetProperty("version").GetInt32());
        Assert.Equal(10, restoredRule.GetProperty("condition").GetProperty("durationSeconds").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync($"/api/v1/rules/{id}/preview?tenantId={tenant.Id}", new { values = new { temperature = 31 } })).StatusCode);
    }

    [Fact]
    public async Task Bound_dashboard_validates_model_and_tenant_before_saving()
    {
        var (tenant, product) = await CreateProductAsync();
        using var scope = factory.Services.CreateScope();
        var device = Device.Create(Guid.NewGuid(), tenant.Id, product.Id, null, "看板设备", Guid.NewGuid().ToString(), DateTimeOffset.UtcNow);
        await scope.ServiceProvider.GetRequiredService<IDeviceStore>().AddAsync(device);
        object Request(Guid deviceId, string point, long revision) => new
        {
            tenantId = tenant.Id,
            name = "环境看板",
            expectedRevision = revision,
            widgets = new[] { new { widgetId = "environment", type = "telemetry-trend", title = "环境温度", x = 0, y = 0, width = 12, height = 5,
                configuration = new { deviceId, pointId = point, timePreset = "24h" } } }
        };
        var saved = await _client.PutAsJsonAsync("/api/v1/dashboard/", Request(device.Id, "temperature", 0));
        saved.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync("/api/v1/dashboard/", Request(device.Id, "absent", 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync("/api/v1/dashboard/", Request(Guid.NewGuid(), "temperature", 1))).StatusCode);
        var dashboard = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/?tenantId={tenant.Id}");
        Assert.Equal(1, dashboard.GetProperty("dashboard").GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Current_capabilities_do_not_require_access_management_permission()
    {
        var (tenant, _) = await CreateProductAsync();
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ITenantAccessStore>().UpsertMembershipAsync(TenantMembership.Create(tenant.Id, "read-only", TenantRole.Viewer, DateTimeOffset.UtcNow));
        using var viewer = factory.CreateClient();
        viewer.DefaultRequestHeaders.Add("X-Actor-Id", "read-only");
        var response = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/tenants/{tenant.Id}/capabilities");
        var permissions = response.GetProperty("permissions").EnumerateArray().ToArray();
        Assert.Contains(permissions, item => item.GetProperty("action").GetString() == PlatformActions.DevicesRead);
        Assert.DoesNotContain(permissions, item => item.GetProperty("action").GetString() == PlatformActions.AccessManage);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/tenants/{tenant.Id}/access-catalog")).StatusCode);
    }

    private async Task<(TenantResponse Tenant, ProfileVersionResponse Product)> CreateProductAsync()
    {
        var tenantResponse = await _client.PostAsJsonAsync("/api/v1/tenants/", new CreateTenantRequest(Guid.NewGuid().ToString(), null));
        tenantResponse.EnsureSuccessStatusCode();
        var tenant = await tenantResponse.Content.ReadFromJsonAsync<TenantResponse>() ?? throw new InvalidOperationException();
        var response = await _client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(tenant.Id, "温湿度", "Test", Guid.NewGuid().ToString(), DriverId: "simulator",
            Properties: [new PointDefinitionDto("temperature", "温度", "Decimal", "Read", "℃", SamplingMode: "Push"), new PointDefinitionDto("humidity", "湿度", "Decimal", "Read", "%", SamplingMode: "Push")]));
        response.EnsureSuccessStatusCode();
        var profile = await response.Content.ReadFromJsonAsync<ProfileVersionResponse>() ?? throw new InvalidOperationException();
        var published = await _client.PostAsJsonAsync($"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}", new PublishProfileRequest(profile.Revision));
        published.EnsureSuccessStatusCode();
        return (tenant, await published.Content.ReadFromJsonAsync<ProfileVersionResponse>() ?? throw new InvalidOperationException());
    }
}
