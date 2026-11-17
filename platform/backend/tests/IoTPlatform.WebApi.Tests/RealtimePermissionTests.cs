using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Devices;
using IoTPlatform.BuildingBlocks.Contracts.Products;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class RealtimePermissionTests(SimulatorApiFactory factory) : IClassFixture<SimulatorApiFactory>
{
    [Fact]
    public async Task Connected_and_reconnected_users_cannot_bypass_device_denials_or_membership_revocation()
    {
        using var client = factory.CreateClient();
        var tenant = await CreateTenant(client);
        var other = await CreateTenant(client);
        var subject = $"realtime-{Guid.NewGuid():N}";
        using (var identity = new HttpRequestMessage(HttpMethod.Get, "/api/v1/account"))
        { identity.Headers.Add("X-Actor-Id", subject); (await client.SendAsync(identity)).EnsureSuccessStatusCode(); }
        (await client.PutAsJsonAsync($"/api/v1/tenants/{tenant.Id}/members/{subject}", new UpsertTenantMembershipRequest("Viewer"))).EnsureSuccessStatusCode();
        var blockedDevice = (await CreateDevice(client, tenant.Id)).Id; var allowedDevice = (await CreateDevice(client, tenant.Id)).Id;
        (await client.PostAsJsonAsync($"/api/v1/tenants/{tenant.Id}/grants",
            new CreateResourceGrantRequest(subject, "device", blockedDevice, "telemetry.read", "Deny"))).EnsureSuccessStatusCode();
        await using var reader = Connect(subject);
        await using var owner = Connect("development-admin");
        var readerEvents = new ConcurrentQueue<PlatformRealtimeEvent>();
        var ownerEvents = Channel.CreateUnbounded<PlatformRealtimeEvent>();
        var readerChannel = Channel.CreateUnbounded<PlatformRealtimeEvent>();
        reader.On<PlatformRealtimeEvent>("platformEvent", value => { readerEvents.Enqueue(value); readerChannel.Writer.TryWrite(value); });
        owner.On<PlatformRealtimeEvent>("platformEvent", value => ownerEvents.Writer.TryWrite(value));
        await reader.StartAsync(); await owner.StartAsync();
        await reader.InvokeAsync("JoinTenant", tenant.Id); await owner.InvokeAsync("JoinTenant", tenant.Id);
        await Assert.ThrowsAsync<HubException>(() => reader.InvokeAsync("JoinTenant", other.Id));
        var publisher = factory.Services.GetRequiredService<IPlatformRealtimePublisher>();
        foreach (var type in new[] { "telemetry.updated", "command.updated", "alarm.updated", "device.event.received" })
            await publisher.PublishAsync(Event(tenant.Id, blockedDevice, type, type));
        await publisher.PublishAsync(Event(tenant.Id, allowedDevice, "telemetry.updated", "allowed"));
        await ReadUntil(readerChannel.Reader, "allowed"); await ReadUntil(ownerEvents.Reader, "allowed");
        Assert.Single(readerEvents); Assert.DoesNotContain(readerEvents, e => e.Payload.GetProperty("deviceId").GetGuid() == blockedDevice);
        (await client.PutAsJsonAsync($"/api/v1/tenants/{tenant.Id}/members/{subject}", new UpsertTenantMembershipRequest("Viewer", false))).EnsureSuccessStatusCode();
        await publisher.PublishAsync(Event(tenant.Id, allowedDevice, "telemetry.updated", "revoked"));
        await ReadUntil(ownerEvents.Reader, "revoked");
        await Assert.ThrowsAsync<HubException>(() => reader.InvokeAsync("JoinTenant", tenant.Id));
        await reader.StopAsync(); await reader.StartAsync();
        await Assert.ThrowsAsync<HubException>(() => reader.InvokeAsync("JoinTenant", tenant.Id));
        Assert.Single(readerEvents);
        (await client.PutAsJsonAsync($"/api/v1/tenants/{tenant.Id}/members/{subject}", new UpsertTenantMembershipRequest("Viewer"))).EnsureSuccessStatusCode();
        await reader.InvokeAsync("JoinTenant", tenant.Id);
        await publisher.PublishAsync(Event(tenant.Id, blockedDevice, "telemetry.updated", "still-denied"));
        await publisher.PublishAsync(Event(tenant.Id, allowedDevice, "telemetry.updated", "restored"));
        await ReadUntil(readerChannel.Reader, "restored");
        Assert.Equal(2, readerEvents.Count);
    }

    [Fact]
    public async Task Credential_contract_issues_real_pre_shared_keys_and_rejects_fake_certificates()
    {
        using var client = factory.CreateClient(); var tenant = await CreateTenant(client);
        var device = await CreateDevice(client, tenant.Id);
        var path = $"/api/v1/devices/{device.Id}/credentials?tenantId={tenant.Id}";
        var invalid = await client.PostAsJsonAsync(path, new IssueDeviceCredentialRequest("ClientCertificate", "cert", null));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("device.certificate_unsupported", await invalid.Content.ReadAsStringAsync());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(path)).EnumerateArray());
        var issued = await client.PostAsJsonAsync(path, new IssueDeviceCredentialRequest("PreSharedKey", "key-auto", DateTimeOffset.UtcNow.AddDays(90)));
        issued.EnsureSuccessStatusCode(); var key = (await issued.Content.ReadFromJsonAsync<IssuedDeviceCredentialResponse>())!;
        Assert.StartsWith("iot_", key.Secret);
        var listed = await client.GetStringAsync(path); Assert.DoesNotContain(key.Secret, listed);
        var expired = await client.PostAsJsonAsync(path, new IssueDeviceCredentialRequest("ApiToken", "expired", DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        (await client.PostAsync($"/api/v1/devices/{device.Id}/credentials/{key.Credential.Id}/revoke?tenantId={tenant.Id}", null)).EnsureSuccessStatusCode();
        Assert.Contains("Revoked", await client.GetStringAsync(path));
    }

    private static async Task<DeviceResponse> CreateDevice(HttpClient client, Guid tenantId)
    {
        var response = await client.PostAsJsonAsync("/api/v1/products/", new CreateProductProfileRequest(tenantId, "接入", "Test", Guid.NewGuid().ToString("N"), DriverId: "simulator"));
        response.EnsureSuccessStatusCode(); var profile = (await response.Content.ReadFromJsonAsync<ProfileVersionResponse>())!;
        var published = await client.PostAsJsonAsync($"/api/v1/products/{profile.Id}/publish?tenantId={tenantId}", new PublishProfileRequest(profile.Revision));
        Assert.True(published.IsSuccessStatusCode, await published.Content.ReadAsStringAsync());
        var created = await client.PostAsJsonAsync("/api/v1/devices/", new CreateDeviceRequest(tenantId, profile.Id, null, "设备", Guid.NewGuid().ToString("N")));
        created.EnsureSuccessStatusCode(); return (await created.Content.ReadFromJsonAsync<DeviceResponse>())!;
    }

    private HubConnection Connect(string subject) => new HubConnectionBuilder().WithUrl("http://localhost/hubs/platform", options =>
    { options.Transports = HttpTransportType.LongPolling; options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler(); options.Headers["X-Actor-Id"] = subject; }).Build();
    private static async Task ReadUntil(ChannelReader<PlatformRealtimeEvent> events, string correlation)
    { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); while ((await events.ReadAsync(timeout.Token)).CorrelationId != correlation) { } }
    private static PlatformRealtimeEvent Event(Guid tenant, Guid device, string type, string correlation) => new(tenant, type,
        type.StartsWith("command") ? "command" : type.StartsWith("alarm") ? "alarm" : "device", type.EndsWith("updated") && !type.StartsWith("telemetry") ? Guid.NewGuid() : device,
        correlation, DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(new { deviceId = device, secret = "restricted-reading", value = 23 }));
    private static async Task<TenantResponse> CreateTenant(HttpClient client)
    { var response = await client.PostAsJsonAsync("/api/v1/tenants/", new CreateTenantRequest($"Realtime-{Guid.NewGuid():N}", null)); response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<TenantResponse>())!; }
}
