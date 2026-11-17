using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class PlatformConfigurationApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Group_edit_commits_details_and_members_in_one_revision_and_preserves_legacy_updates()
    {
        var (tenant, _, device) = await CreateAsync();
        var created = await _client.PostAsJsonAsync("/api/v1/fleet/groups", new { tenantId = tenant.Id, name = "编辑前" });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"/api/v1/fleet/groups/{id}?tenantId={tenant.Id}";
        var update = await _client.PutAsJsonAsync(path, new { expectedRevision = 1, name = "编辑后", deviceIds = new[] { device.Id } });
        update.EnsureSuccessStatusCode();
        var saved = await update.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, saved.GetProperty("revision").GetInt64());
        Assert.Equal(device.Id, saved.GetProperty("deviceIds")[0].GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(path, new { expectedRevision = 2, name = "失败改名", deviceIds = new[] { Guid.NewGuid() } })).StatusCode);
        var afterFailure = (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/fleet/groups?tenantId={tenant.Id}")).EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id);
        Assert.Equal("编辑后", afterFailure.GetProperty("name").GetString());
        Assert.Equal(2, afterFailure.GetProperty("revision").GetInt64());
        var legacy = await _client.PutAsJsonAsync(path, new { expectedRevision = 2, name = "仅改名称" });
        legacy.EnsureSuccessStatusCode();
        Assert.Equal(device.Id, (await legacy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deviceIds")[0].GetGuid());
    }

    [Fact]
    public async Task Default_runtime_does_not_generate_device_replies()
    {
        var configuration = await _client.GetFromJsonAsync<JsonElement>("/api/v1/configuration/public");
        var runtime = configuration.GetProperty("runtime");
        Assert.False(runtime.GetProperty("simulatedDeviceReplies").GetBoolean());
        Assert.False(runtime.GetProperty("centralCommandWorkerEnabled").GetBoolean());
        using var scope = factory.Services.CreateScope();
        Assert.NotEqual("SimulatorCommandTransport", scope.ServiceProvider.GetRequiredService<IoTPlatform.Modules.Commands.ICommandTransport>().GetType().Name);
    }

    [Fact]
    public async Task Map_locations_are_real_tenant_scoped_versioned_and_reject_invalid_coordinates()
    {
        var (tenant, _, device) = await CreateAsync();
        var settings = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/map/settings?tenantId={tenant.Id}");
        Assert.Equal(TenantMapSettings.DefaultStyleUrl, settings.GetProperty("styleUrl").GetString());
        var path = $"/api/v1/map/devices/{device.Id}?tenantId={tenant.Id}";
        object Request(double longitude, long revision) => new { source = "Fixed", longitude, latitude = 0, label = "1 号楼东门", maximumAgeSeconds = 300, expectedRevision = revision };
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(path, Request(181, 0))).StatusCode);
        (await _client.PutAsJsonAsync(path, Request(0, 0))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(path, Request(20, 0))).StatusCode);
        var rows = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/map/locations?tenantId={tenant.Id}");
        Assert.Equal(0, rows.GetProperty("items")[0].GetProperty("longitude").GetDouble());
        Assert.Equal("Fixed", rows.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.Equal("1 号楼东门", rows.GetProperty("items")[0].GetProperty("label").GetString());
        var (other, _, _) = await CreateAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync($"/api/v1/map/devices/{device.Id}?tenantId={other.Id}", Request(10, 0))).StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<JsonElement>($"/api/v1/map/locations?tenantId={other.Id}")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync($"/api/v1/map/settings?tenantId={tenant.Id}", new { styleUrl = "http://insecure/style", expectedRevision = 0 })).StatusCode);
        (await _client.DeleteAsync(path + "&expectedRevision=1")).EnsureSuccessStatusCode();
        Assert.Empty((await _client.GetFromJsonAsync<JsonElement>($"/api/v1/map/locations?tenantId={tenant.Id}")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Dynamic_positions_require_valid_same_report_coordinates_and_expose_staleness()
    {
        var (tenant, _, device) = await CreateAsync();
        var path = $"/api/v1/map/devices/{device.Id}?tenantId={tenant.Id}";
        (await _client.PutAsJsonAsync(path, new { source = "Telemetry", longitudePointId = "longitude", latitudePointId = "latitude", maximumAgeSeconds = 300, expectedRevision = 0 })).EnsureSuccessStatusCode();
        async Task<JsonElement> Row() => (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/map/locations?tenantId={tenant.Id}")).GetProperty("items")[0];
        Assert.Equal("Missing", (await Row()).GetProperty("status").GetString());
        using var scope = factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ILatestDeviceStateStore>();
        var now = DateTimeOffset.UtcNow;
        async Task Sample(string point, double value, string message, DateTimeOffset at, TelemetryQuality quality = TelemetryQuality.Good) =>
            await store.ApplyAsync(new(tenant.Id, device.Id, point, JsonSerializer.SerializeToElement(value), at, now, null, quality, DeviceMessageSource.Device, message));
        await Sample("longitude", 113.2, "report-1", now); await Sample("latitude", 23.1, "report-1", now);
        Assert.Equal("Live", (await Row()).GetProperty("status").GetString());
        await Sample("longitude", 113.3, "report-2", now.AddSeconds(1));
        var invalid = await Row(); Assert.Equal("Invalid", invalid.GetProperty("status").GetString()); Assert.Equal(JsonValueKind.Null, invalid.GetProperty("longitude").ValueKind);
        await Sample("latitude", 23.2, "report-2", now.AddSeconds(1), TelemetryQuality.Bad);
        Assert.Equal("Invalid", (await Row()).GetProperty("status").GetString());
        var (_, _, staleDevice) = await CreateDeviceAsync(tenant);
        (await _client.PutAsJsonAsync($"/api/v1/map/devices/{staleDevice.Id}?tenantId={tenant.Id}", new { source = "Telemetry", longitudePointId = "longitude", latitudePointId = "latitude", maximumAgeSeconds = 30, expectedRevision = 0 })).EnsureSuccessStatusCode();
        foreach (var point in new[] { "longitude", "latitude" })
            await store.ApplyAsync(new(tenant.Id, staleDevice.Id, point, JsonSerializer.SerializeToElement(12.0), now.AddMinutes(-10), now, null, TelemetryQuality.Good, DeviceMessageSource.Device, "old-report"));
        var stale = (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/map/locations?tenantId={tenant.Id}")).GetProperty("items").EnumerateArray().Single(row => row.GetProperty("deviceId").GetGuid() == staleDevice.Id);
        Assert.Equal("Stale", stale.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Multiple_visualizations_support_crud_real_counts_scope_validation_and_read_only_access()
    {
        var (tenant, _, device) = await CreateAsync();
        using var scope = factory.Services.CreateScope();
        var alarmStore = scope.ServiceProvider.GetRequiredService<IAlarmStore>();
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 1005; index++)
            await alarmStore.UpsertAsync(new(Guid.NewGuid(), tenant.Id, Guid.NewGuid(), device.Id, "alarm." + index, AlarmSeverity.Warning, AlarmStatus.Active, "test fixture", "fixture", 1, now, now, null, null, null, null));
        object Request(long revision, string point = "temperature", Guid? groupId = null) => new
        {
            tenantId = tenant.Id,
            name = "设备监控",
            style = "Monitoring",
            expectedRevision = revision,
            groupId,
            widgets = new[] {
                new { widgetId = "total", type = "alarm-metric", title = "活动告警", x = 0, y = 0, width = 3, height = 2, configuration = new { deviceId = device.Id, pointId = point } },
                new { widgetId = "trend", type = "telemetry-trend", title = "设备温度", x = 0, y = 2, width = 12, height = 4, configuration = new { deviceId = device.Id, pointId = point } }
            }
        };
        var response = await _client.PostAsJsonAsync("/api/v1/visualizations/", Request(0)); response.EnsureSuccessStatusCode();
        var dashboard = await response.Content.ReadFromJsonAsync<JsonElement>(); var id = dashboard.GetProperty("id").GetGuid();
        var data = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{id}/data?tenantId={tenant.Id}");
        Assert.Equal(1, data.GetProperty("total").GetInt32()); Assert.Equal(1005, data.GetProperty("activeAlarms").GetInt32());
        Assert.Equal("Warning", data.GetProperty("alarms")[0].GetProperty("severity").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync($"/api/v1/visualizations/{id}", Request(1, "absent"))).StatusCode);
        (await _client.PutAsJsonAsync($"/api/v1/visualizations/{id}", Request(1))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync($"/api/v1/visualizations/{id}", Request(1))).StatusCode);
        var fleet = scope.ServiceProvider.GetRequiredService<FleetService>();
        var group = await fleet.CreateGroupAsync(tenant.Id, null, "现场分组", null);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/visualizations/", Request(0, groupId: group.Id))).StatusCode);
        group = await fleet.ReplaceMembersAsync(tenant.Id, group.Id, group.Revision, [device.Id], new HashSet<Guid> { device.Id });
        var scopedResponse = await _client.PostAsJsonAsync("/api/v1/visualizations/", Request(0, groupId: group.Id)); scopedResponse.EnsureSuccessStatusCode();
        var scopedId = (await scopedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await fleet.ReplaceMembersAsync(tenant.Id, group.Id, group.Revision, [], new HashSet<Guid> { device.Id });
        var scopedData = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{scopedId}/data?tenantId={tenant.Id}");
        Assert.Contains(scopedData.GetProperty("invalidWidgetIds").EnumerateArray(), item => item.GetString() == "trend");
        var access = scope.ServiceProvider.GetRequiredService<ITenantAccessStore>();
        await access.UpsertMembershipAsync(TenantMembership.Create(tenant.Id, "geo-viewer", TenantRole.Viewer, now));
        using var viewer = factory.CreateClient(); viewer.DefaultRequestHeaders.Add("X-Actor-Id", "geo-viewer");
        (await viewer.GetAsync($"/api/v1/visualizations/{id}?tenantId={tenant.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/v1/visualizations/{id}", Request(2))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/v1/map/devices/{device.Id}?tenantId={tenant.Id}", new { source = "Fixed", longitude = 0, latitude = 0, maximumAgeSeconds = 300, expectedRevision = 0 })).StatusCode);
        var page = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/alarms/query?tenantId={tenant.Id}&limit=500");
        Assert.True(page.GetProperty("hasMore").GetBoolean()); Assert.Equal(1005, page.GetProperty("total").GetInt32());
        var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        Assert.Equal(500, (await _client.GetFromJsonAsync<JsonElement>($"/api/v1/alarms/query?tenantId={tenant.Id}&limit=500&cursor={cursor}")).GetProperty("items").GetArrayLength());
        await access.AddGrantAsync(ResourceGrant.Create(Guid.NewGuid(), tenant.Id, "geo-viewer", "alarm", null, PlatformActions.AlarmsRead, GrantEffect.Deny, now));
        var restricted = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{id}/data?tenantId={tenant.Id}");
        Assert.False(restricted.GetProperty("alarmAccess").GetBoolean()); Assert.Equal(JsonValueKind.Null, restricted.GetProperty("activeAlarms").ValueKind);
        Assert.Equal(1, restricted.GetProperty("total").GetInt32());
        var alarmsDeny = (await access.ListGrantsAsync(tenant.Id, "geo-viewer")).Single(grant => grant.Action == PlatformActions.AlarmsRead);
        await access.RemoveGrantAsync(tenant.Id, alarmsDeny.Id);
        await access.AddGrantAsync(ResourceGrant.Create(Guid.NewGuid(), tenant.Id, "geo-viewer", "device", device.Id, PlatformActions.DevicesRead, GrantEffect.Deny, now));
        var filtered = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/visualizations/{id}/data?tenantId={tenant.Id}");
        Assert.Equal(0, filtered.GetProperty("total").GetInt32()); Assert.Equal(0, filtered.GetProperty("activeAlarms").GetInt32());
        Assert.Empty((await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/alarms/query?tenantId={tenant.Id}")).GetProperty("items").EnumerateArray());
        (await _client.DeleteAsync($"/api/v1/visualizations/{id}?tenantId={tenant.Id}&expectedRevision=2")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/visualizations/{id}?tenantId={tenant.Id}")).StatusCode);
    }

    [Fact]
    public async Task Device_profile_and_configuration_are_updated_atomically_with_one_revision()
    {
        var (tenant, _, device) = await CreateAsync();
        var created = await _client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(tenant.Id, "新模型", "Configured", Guid.NewGuid().ToString(), DriverId: "simulator", DeviceConfigSchema: """{"type":"object","required":["station"],"properties":{"station":{"type":"integer","minimum":1}}}"""));
        created.EnsureSuccessStatusCode(); var profile = await created.Content.ReadFromJsonAsync<ProfileVersionResponse>() ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync($"/api/v1/products/{profile.Id}/publish?tenantId={tenant.Id}", new PublishProfileRequest(profile.Revision))).EnsureSuccessStatusCode();
        object Request(string config, long revision) => new { productProfileId = profile.Id, name = "现场设备", transportConfig = "{}", deviceConfig = config, expectedRevision = revision };
        var path = $"/api/v1/devices/{device.Id}/configuration?tenantId={tenant.Id}";
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(path, Request("{}", 1))).StatusCode);
        var before = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/devices/{device.Id}?tenantId={tenant.Id}"); Assert.Equal(device.ProductProfileId, before.GetProperty("productProfileId").GetGuid());
        var updated = await _client.PutAsJsonAsync(path, Request("{\"station\":2}", 1)); updated.EnsureSuccessStatusCode();
        var row = await updated.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(profile.Id, row.GetProperty("productProfileId").GetGuid()); Assert.Equal(2, row.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(path, Request("{\"station\":3}", 1))).StatusCode);
    }

    private async Task<(TenantResponse, ProfileVersionResponse, Device)> CreateAsync()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/tenants/", new CreateTenantRequest(Guid.NewGuid().ToString(), null)); response.EnsureSuccessStatusCode();
        return await CreateDeviceAsync(await response.Content.ReadFromJsonAsync<TenantResponse>() ?? throw new InvalidOperationException());
    }

    private async Task<(TenantResponse, ProfileVersionResponse, Device)> CreateDeviceAsync(TenantResponse tenant)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(tenant.Id, "环境采集", "Fixture", Guid.NewGuid().ToString(), DriverId: "simulator", Properties: [new("temperature", "温度", "Decimal", "Read", SamplingMode: "Push"), new("longitude", "经度", "Decimal", "Read", SamplingMode: "Push"), new("latitude", "纬度", "Decimal", "Read", SamplingMode: "Push")]));
        response.EnsureSuccessStatusCode(); var product = await response.Content.ReadFromJsonAsync<ProfileVersionResponse>() ?? throw new InvalidOperationException();
        (await _client.PostAsJsonAsync($"/api/v1/products/{product.Id}/publish?tenantId={tenant.Id}", new PublishProfileRequest(product.Revision))).EnsureSuccessStatusCode();
        var device = Device.Create(Guid.NewGuid(), tenant.Id, product.Id, null, "现场传感器", Guid.NewGuid().ToString(), DateTimeOffset.UtcNow);
        using var scope = factory.Services.CreateScope(); await scope.ServiceProvider.GetRequiredService<IDeviceStore>().AddAsync(device);
        return (tenant, product, device);
    }
}
