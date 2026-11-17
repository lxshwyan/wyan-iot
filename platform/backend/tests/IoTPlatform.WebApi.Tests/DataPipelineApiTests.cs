using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Devices;
using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Diagnostics;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class DataPipelineApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Authenticated_malformed_payload_is_visible_as_decode_failure()
    {
        var target = await CreateAsync();
        using var request = Request(target, "{broken-json");
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var id = response.Headers.GetValues("X-Ingress-Trace-Id").Single();
        Assert.Equal("Recorded", response.Headers.GetValues("X-Ingress-Diagnostics").Single());
        var trace = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/device-pipeline/{id}?tenantId={target.Tenant}");
        Assert.True(trace.GetProperty("identityVerified").GetBoolean());
        var failed = trace.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("outcome").GetString() == "Failed");
        Assert.Equal("Decode", failed.GetProperty("stage").GetString());
        Assert.DoesNotContain(target.Secret, trace.GetRawText());
    }

    [Fact]
    public async Task Future_clock_is_time_failure_and_not_reported_as_saved()
    {
        var target = await CreateAsync();
        using var request = Request(target, JsonSerializer.Serialize(Message(target, DateTimeOffset.UtcNow.AddHours(1)), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var id = response.Headers.GetValues("X-Ingress-Trace-Id").Single();
        var trace = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/device-pipeline/{id}?tenantId={target.Tenant}");
        Assert.Equal("Failed", trace.GetProperty("state").GetString());
        Assert.Contains(trace.GetProperty("steps").EnumerateArray(), s => s.GetProperty("stage").GetString() == "Time" && s.GetProperty("outcome").GetString() == "Failed");
        Assert.DoesNotContain(trace.GetProperty("steps").EnumerateArray(), s => s.GetProperty("stage").GetString() == "Persist");
        Assert.Empty((await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/{target.Device}/state?tenantId={target.Tenant}")).EnumerateArray());
    }

    [Fact]
    public async Task Saved_trace_has_actual_receipt_and_enforces_device_and_tenant_access()
    {
        var target = await CreateAsync();
        using var request = Request(target, JsonSerializer.Serialize(Message(target, DateTimeOffset.UtcNow), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var response = await _client.SendAsync(request); response.EnsureSuccessStatusCode();
        var id = response.Headers.GetValues("X-Ingress-Trace-Id").Single();
        var trace = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/device-pipeline/{id}?tenantId={target.Tenant}");
        Assert.Equal("Stored", trace.GetProperty("state").GetString());
        var records = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/device-pipeline/?tenantId={target.Tenant}&deviceId={target.Device}");
        Assert.Equal(1, records.GetProperty("total").GetInt32());
        Assert.Equal(target.Device, records.GetProperty("items")[0].GetProperty("deviceId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/device-pipeline/{id}?tenantId={Guid.NewGuid()}")).StatusCode);
        using var denied = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/device-pipeline/?tenantId={target.Tenant}&deviceId={target.Device}");
        denied.Headers.Add("X-Actor-Id", $"unassigned-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(denied)).StatusCode);
    }

    [Fact]
    public async Task Edge_status_is_tenant_scoped_and_actions_are_confirmed_idempotent_pending_work()
    {
        var target = await CreateAsync(); var hiddenTenant = Guid.NewGuid(); var hiddenDevice = Guid.NewGuid();
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>().UpsertAsync(new("edge-" + target.Device,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [], [], Edge: new([
                new(target.Tenant, target.Device, 2, 1, 3, 500, DateTimeOffset.UtcNow, "edge.profile_unavailable"),
                new(hiddenTenant, hiddenDevice, 99, 99, 99, 900, DateTimeOffset.UtcNow, "hidden")], DateTimeOffset.UtcNow, false, 268435456, 50000, 72, 1000, 10000)));
        var response = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/device-pipeline/edge?tenantId={target.Tenant}&deviceId={target.Device}");
        var gateway = Assert.Single(response.EnumerateArray());
        Assert.Equal(target.Device, Assert.Single(gateway.GetProperty("devices").EnumerateArray()).GetProperty("deviceId").GetGuid());
        Assert.DoesNotContain(hiddenDevice.ToString(), response.GetRawText());
        var request = new { tenantId = target.Tenant, deviceId = target.Device, gatewayId = "edge-" + target.Device, action = "RetryQuarantined", requestId = Guid.NewGuid() };
        var accepted = await _client.PostAsJsonAsync("/api/v1/device-pipeline/edge/actions", request);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Pending", job.GetProperty("state").GetString());
        var again = await _client.PostAsJsonAsync("/api/v1/device-pipeline/edge/actions", request);
        Assert.Equal(job.GetProperty("id").GetGuid(), (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        var discard = await _client.PostAsJsonAsync("/api/v1/device-pipeline/edge/actions", new { tenantId = target.Tenant, deviceId = target.Device, request.gatewayId, action = "DiscardExpired", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, discard.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/device-pipeline/edge/actions/{job.GetProperty("id").GetGuid()}?tenantId={Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Calculated_values_reach_latest_and_history_but_device_writes_to_calculated_points_are_rejected()
    {
        var target = await CreateAsync(true);
        using (var request = Request(target, JsonSerializer.Serialize(Message(target, DateTimeOffset.UtcNow), new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            (await _client.SendAsync(request)).EnsureSuccessStatusCode();
        var saved = await _client.PutAsJsonAsync("/api/v1/calculated-points/", new
        {
            tenantId = target.Tenant,
            deviceId = target.Device,
            pointId = "derived",
            operation = "Linear",
            inputs = new[] { new { deviceId = target.Device, pointId = "temperature" } },
            factor = 2,
            offset = 1,
            intervalSeconds = 3600
        });
        saved.EnsureSuccessStatusCode(); var definition = await saved.Content.ReadFromJsonAsync<JsonElement>();
        var id = definition.GetProperty("id").GetGuid();
        (await _client.PostAsync($"/api/v1/calculated-points/{id}/evaluate?tenantId={target.Tenant}", null)).EnsureSuccessStatusCode();
        JsonElement latest = default;
        for (var i = 0; i < 40; i++)
        {
            latest = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/{target.Device}/state?tenantId={target.Tenant}");
            if (latest.EnumerateArray().Any(p => p.GetProperty("pointId").GetString() == "derived")) break;
            await Task.Delay(50);
        }
        Assert.Equal(48, latest.EnumerateArray().Single(p => p.GetProperty("pointId").GetString() == "derived").GetProperty("value").GetDouble());
        var history = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/{target.Device}/telemetry?tenantId={target.Tenant}&pointId=derived&from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(1).ToString("O"))}");
        Assert.Single(history.GetProperty("items").EnumerateArray());
        using var forbidden = Request(target, JsonSerializer.Serialize(Message(target, DateTimeOffset.UtcNow) with { Payload = new Dictionary<string, JsonElement> { ["derived"] = JsonSerializer.SerializeToElement(999) } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(forbidden)).StatusCode);
        var noLoop = await _client.PutAsJsonAsync("/api/v1/calculated-points/", new
        {
            tenantId = target.Tenant,
            deviceId = target.Device,
            pointId = "derived",
            operation = "Linear",
            expectedVersion = 1,
            inputs = new[] { new { deviceId = target.Device, pointId = "derived" } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, noLoop.StatusCode);
    }

    [Fact]
    public async Task Discovered_candidate_registration_keeps_real_hints_and_is_idempotent_without_activation()
    {
        var target = await CreateAsync(); DeviceDiscovery candidate;
        using (var scope = factory.Services.CreateScope())
        {
            candidate = await scope.ServiceProvider.GetRequiredService<DiscoveryCatalog>().ObserveAsync(target.Tenant, target.Device, target.Profile,
                "mqtt.normalized", "found-" + Guid.NewGuid().ToString("N"), "发现设备", "Device", JsonSerializer.SerializeToElement(new { host = "192.0.2.10", password = "private with spaces" }), JsonSerializer.SerializeToElement(new { }));
        }
        Assert.DoesNotContain("private with spaces", candidate.TransportConfig);
        var request = new CreateDeviceRequest(target.Tenant, target.Profile, null, candidate.Name, candidate.ExternalId,
            TransportConfig: candidate.TransportConfig, DeviceConfig: candidate.DeviceConfig, DiscoveryId: candidate.Id);
        var first = await _client.PostAsJsonAsync("/api/v1/devices/", request); first.EnsureSuccessStatusCode();
        var created = (await first.Content.ReadFromJsonAsync<DeviceResponse>())!;
        Assert.Equal("Provisioning", created.LifecycleStatus);
        var second = await _client.PostAsJsonAsync("/api/v1/devices/", request); second.EnsureSuccessStatusCode();
        Assert.Equal(created.Id, (await second.Content.ReadFromJsonAsync<DeviceResponse>())!.Id);
        var actual = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/device-discoveries/{candidate.Id}?tenantId={target.Tenant}");
        Assert.Equal(created.Id, actual.GetProperty("registeredDeviceId").GetGuid());
    }

    [Fact]
    public async Task A_dashboard_can_follow_a_selected_device_and_personal_default_is_tenant_scoped()
    {
        var target = await CreateAsync();
        var created = await _client.PostAsJsonAsync("/api/v1/devices/", new CreateDeviceRequest(target.Tenant, target.Profile, null, "第二设备", Guid.NewGuid().ToString()));
        created.EnsureSuccessStatusCode(); var other = (await created.Content.ReadFromJsonAsync<DeviceResponse>())!;
        var saved = await _client.PostAsJsonAsync("/api/v1/visualizations/", new
        {
            tenantId = target.Tenant,
            name = "可复用看板",
            style = "Monitoring",
            expectedRevision = 0,
            widgets = new[] { new { widgetId = "value", type = "telemetry-value", title = "温度", x = 0, y = 0, width = 3, height = 2,
                configuration = new { deviceId = target.Device, pointId = "temperature", deviceAlias = "primary" } } }
        });
        saved.EnsureSuccessStatusCode(); var id = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var view = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{id}/data?tenantId={target.Tenant}&aliasDeviceId={other.Id}");
        Assert.Equal(other.Id, view.GetProperty("effectiveWidgets")[0].GetProperty("configuration").GetProperty("deviceId").GetGuid());
        Assert.Empty(view.GetProperty("invalidWidgetIds").EnumerateArray());
        var hidden = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{id}/data?tenantId={target.Tenant}&aliasDeviceId={Guid.NewGuid()}");
        Assert.Contains(hidden.GetProperty("invalidWidgetIds").EnumerateArray(), item => item.GetString() == "value");
        (await _client.PutAsJsonAsync("/api/v1/visualizations/default", new { tenantId = target.Tenant, dashboardId = id, expectedRevision = 0 })).EnsureSuccessStatusCode();
        var preference = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/default?tenantId={target.Tenant}");
        Assert.Equal(id, preference.GetProperty("dashboardId").GetGuid());
        var another = await CreateAsync(); var empty = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/default?tenantId={another.Tenant}");
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("dashboardId").ValueKind);
    }

    private static HttpRequestMessage Request(Target target, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/ingress/http/{target.Tenant}/{target.Device}")
        { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Device-Key-Id", "ingress");
        request.Headers.Authorization = new("Device", target.Secret);
        return request;
    }

    private static IngestDeviceMessageRequest Message(Target target, DateTimeOffset time) => new("1.0", Guid.NewGuid().ToString("N"),
        target.Tenant, target.Device, null, target.Profile, 1, "Telemetry", "Device", time, 1, "Good", null,
        new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(23.5) });

    private async Task<Target> CreateAsync(bool calculated = false)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/tenants/", new CreateTenantRequest(Guid.NewGuid().ToString(), null));
        response.EnsureSuccessStatusCode();
        var tenant = (await response.Content.ReadFromJsonAsync<TenantResponse>())!;
        response = await _client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(tenant.Id,
            "链路测试传感器", "Test", Guid.NewGuid().ToString(), DriverId: "mqtt.normalized",
            Properties: [new PointDefinitionDto("temperature", "温度", "Decimal", "Read", "℃", SamplingMode: "Push"), .. (calculated ? new[] { new PointDefinitionDto("derived", "计算结果", "Decimal", "Read", SamplingMode: "Calculated") } : Array.Empty<PointDefinitionDto>())]));
        response.EnsureSuccessStatusCode();
        var profile = (await response.Content.ReadFromJsonAsync<ProfileVersionResponse>())!;
        (await _client.PostAsJsonAsync($"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}", new PublishProfileRequest(profile.Revision))).EnsureSuccessStatusCode();
        response = await _client.PostAsJsonAsync("/api/v1/devices/", new CreateDeviceRequest(tenant.Id, profile.Id, null, "链路传感器", Guid.NewGuid().ToString()));
        response.EnsureSuccessStatusCode(); var device = (await response.Content.ReadFromJsonAsync<DeviceResponse>())!;
        response = await _client.PostAsJsonAsync($"/api/v1/devices/{device.Id}/credentials?tenantId={tenant.Id}", new IssueDeviceCredentialRequest("ApiToken", "ingress", DateTimeOffset.UtcNow.AddHours(1)));
        response.EnsureSuccessStatusCode(); var credentials = (await response.Content.ReadFromJsonAsync<IssuedDeviceCredentialResponse>())!;
        (await _client.PostAsJsonAsync($"/api/v1/devices/{device.Id}/activate?tenantId={tenant.Id}", new DeviceRevisionRequest(device.Revision))).EnsureSuccessStatusCode();
        return new(tenant.Id, profile.Id, device.Id, credentials.Secret);
    }

    private sealed record Target(Guid Tenant, Guid Profile, Guid Device, string Secret);
}
