using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class ShadowWorkflowApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Model_validated_parameters_wait_offline_then_require_fresh_readback_and_can_rollback()
    {
        using var client = factory.CreateClient(); var target = await Seed(); var root = $"/api/v1/devices/{target.Device}/shadow"; var scope = $"?tenantId={target.Tenant}";
        foreach (var values in new object[] { new { unknown = 1 }, new { temperature = 20 }, new { setpoint = "wrong" }, new { setpoint = 99 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(root + "/desired" + scope, new { expectedVersion = 0, values })).StatusCode);
        (await client.PutAsJsonAsync(root + "/desired" + scope, new { expectedVersion = 0, values = new { setpoint = 22 } })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(root + "/desired" + scope, new { expectedVersion = 0, values = new { setpoint = 23 } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(root + "/apply" + scope, new { expectedVersion = 1 })).StatusCode);
        var applied = await PostConfirmed(client, root + "/apply" + scope, new { expectedVersion = 1 });
        Assert.Equal("WaitingOnline", applied.GetProperty("state").GetString());
        var duplicate = await PostConfirmed(client, root + "/apply" + scope, new { expectedVersion = 1 });
        Assert.Equal(applied.GetProperty("id").GetGuid(), duplicate.GetProperty("id").GetGuid());
        await SetOnline(target);
        var running = await Wait(client, root + "/applications" + scope, 1, r => r.GetProperty("results").GetArrayLength() > 0 && r.GetProperty("results")[0].GetProperty("commandId").ValueKind == JsonValueKind.String);
        var commandId = running.GetProperty("results")[0].GetProperty("commandId").GetGuid();
        await CompleteCommand(target, commandId);
        await Task.Delay(2200);
        var awaiting = await Wait(client, root + "/applications" + scope, 1, r => r.GetProperty("results")[0].GetProperty("status").GetString() == "AwaitingReport");
        Assert.NotEqual("Applied", awaiting.GetProperty("status").GetString());
        await SetActual(target, 22);
        await Wait(client, root + "/applications" + scope, 1, r => r.GetProperty("status").GetString() == "Applied");
        var rollback = await PostConfirmed(client, root + $"/applications/{applied.GetProperty("id").GetGuid()}/rollback" + scope, new { expectedVersion = 1 });
        Assert.Equal(2, rollback.GetProperty("data").GetProperty("desiredVersion").GetInt64());
        var reverting = await Wait(client, root + "/applications" + scope, 2, r => r.GetProperty("results").GetArrayLength() > 0 && r.GetProperty("results")[0].GetProperty("commandId").ValueKind == JsonValueKind.String);
        await CompleteCommand(target, reverting.GetProperty("results")[0].GetProperty("commandId").GetGuid());
        await SetActual(target, 18);
        var restored = await Wait(client, root + "/applications" + scope, 2, r => r.GetProperty("status").GetString() == "Applied");
        Assert.Equal(18, restored.GetProperty("values").GetProperty("setpoint").GetInt32());
    }

    [Fact]
    public async Task Superseded_and_expired_offline_versions_do_not_send_stale_commands()
    {
        using var client = factory.CreateClient(); var target = await Seed(); var root = $"/api/v1/devices/{target.Device}/shadow"; var scope = $"?tenantId={target.Tenant}";
        (await client.PutAsJsonAsync(root + "/desired" + scope, new { expectedVersion = 0, values = new { setpoint = 20 } })).EnsureSuccessStatusCode();
        await PostConfirmed(client, root + "/apply" + scope, new { expectedVersion = 1 });
        (await client.PutAsJsonAsync(root + "/desired" + scope, new { expectedVersion = 1, values = new { setpoint = 21 } })).EnsureSuccessStatusCode();
        await Wait(client, root + "/applications" + scope, 1, r => r.GetProperty("status").GetString() == "Superseded");
        await PostConfirmed(client, root + "/apply" + scope, new { expectedVersion = 2, expiresAt = DateTimeOffset.UtcNow.AddMilliseconds(200) });
        await Wait(client, root + "/applications" + scope, 2, r => r.GetProperty("status").GetString() == "TimedOut");
        await SetOnline(target); await Task.Delay(2200);
        await using var services = factory.Services.CreateAsyncScope();
        Assert.Empty(await services.ServiceProvider.GetRequiredService<ICommandStore>().ListAsync(target.Tenant, target.Device, null, 100));
    }

    private async Task<(Guid Tenant, Guid Device)> Seed()
    {
        await using var scope = factory.Services.CreateAsyncScope(); var services = scope.ServiceProvider; var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid(); var profileId = Guid.NewGuid();
        await services.GetRequiredService<ITenantAccessStore>().CreateTenantWithOwnerAsync(Tenant.Create(tenant, "Parameters-" + tenant.ToString("N"), now), TenantMembership.Create(tenant, "development-admin", TenantRole.Owner, now));
        var setpoint = PointDefinition.Create("setpoint", "设定温度", CapabilityDataType.Integer, PointAccessMode.Read | PointAccessMode.Write, minimum: 10, maximum: 30);
        var temperature = PointDefinition.Create("temperature", "实际温度", CapabilityDataType.Integer, PointAccessMode.Read);
        await services.GetRequiredService<IProductProfileStore>().AddAsync(ProductProfile.CreateDraft(profileId, profileId, tenant, "Controller", "Test", "P1", 1,
            "core.modbus-tcp", "1.x", "{}", "{}", [setpoint, temperature], [], [], null, "1.x", now).Publish(now));
        await services.GetRequiredService<IDeviceStore>().AddAsync(Device.Register(device, tenant, profileId, null, "Controller", Guid.NewGuid().ToString("N"), DeviceKind.Device, "{}", "{}", now, DeviceConnectionMode.DriverManaged).Activate(now, false));
        await services.GetRequiredService<ILatestDeviceStateStore>().ApplyAsync(new LatestPointValue(tenant, device, "setpoint", JsonSerializer.SerializeToElement(18), now, now, null, TelemetryQuality.Good, DeviceMessageSource.Driver, "initial"));
        return (tenant, device);
    }
    private async Task SetOnline((Guid Tenant, Guid Device) target)
    { await using var scope = factory.Services.CreateAsyncScope(); var now = DateTimeOffset.UtcNow; await scope.ServiceProvider.GetRequiredService<IDeviceConnectionStateStore>().UpsertAsync(DeviceConnectionState.Create(target.Tenant, target.Device, now).MarkOnline("session", now, now)); }
    private async Task SetActual((Guid Tenant, Guid Device) target, int value)
    { await using var scope = factory.Services.CreateAsyncScope(); var now = DateTimeOffset.UtcNow; await scope.ServiceProvider.GetRequiredService<ILatestDeviceStateStore>().ApplyAsync(new LatestPointValue(target.Tenant, target.Device, "setpoint", JsonSerializer.SerializeToElement(value), now, now, null, TelemetryQuality.Good, DeviceMessageSource.Driver, Guid.NewGuid().ToString("N"))); }
    private async Task CompleteCommand((Guid Tenant, Guid Device) target, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var store = scope.ServiceProvider.GetRequiredService<ICommandStore>(); var command = (await store.FindAsync(target.Tenant, id))!;
        var dispatching = command.BeginDispatch(DateTimeOffset.UtcNow); Assert.True(await store.TryUpdateAsync(dispatching, command.Revision));
        var completed = dispatching.ApplyResult(new CommandTransportResult(true, true, true, new Dictionary<string, JsonElement>()), DateTimeOffset.UtcNow);
        Assert.True(await store.TryUpdateAsync(completed, dispatching.Revision));
    }
    private static async Task<JsonElement> PostConfirmed(HttpClient client, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) }; request.Headers.Add("X-Control-Confirmation", "platform.property.write");
        var response = await client.SendAsync(request); Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonElement> Wait(HttpClient client, string path, long version, Func<JsonElement, bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (true)
        {
            var rows = await client.GetFromJsonAsync<JsonElement>(path, timeout.Token);
            foreach (var row in rows.EnumerateArray()) { var data = row.GetProperty("data"); if (data.GetProperty("desiredVersion").GetInt64() == version && predicate(data)) return data; }
            await Task.Delay(100, timeout.Token);
        }
    }
}
