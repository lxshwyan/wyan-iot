using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.Adapters.Identity;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace IoTPlatform.WebApi;

// Subscriptions live in the shared store, so a publisher on another API node can
// re-authorize the recipient before the SignalR backplane routes the message.
internal sealed record RealtimeRecipient(string ConnectionId, ActorPrincipal Actor);

[Authorize]
public sealed class PlatformHub(
    IOptions<PlatformIdentityOptions> identityOptions,
    TenantAccessService access,
    IPlatformDocumentStore documents,
    TimeProvider clock) : Hub
{
    internal const string SubscriptionKind = "realtime-subscription";

    public async Task JoinTenant(Guid tenantId)
    {
        var actor = GetRequiredActor();
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", cancellationToken: Context.ConnectionAborted);
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(10);
        if (long.TryParse(Context.User?.FindFirstValue("exp"), out var exp))
        {
            var tokenExpires = DateTimeOffset.FromUnixTimeSeconds(exp);
            if (tokenExpires <= now) throw new HubException("登录已过期，请重新登录。");
            if (tokenExpires < expires) expires = tokenExpires;
        }
        var id = SubscriptionId(Context.ConnectionId, tenantId);
        var current = await documents.FindAsync(tenantId, SubscriptionKind, id, Context.ConnectionAborted);
        var revision = current?.Revision ?? 0;
        var subscription = new PlatformDocument(id, tenantId, SubscriptionKind, "SignalR", "Active", expires,
            DocumentData.Write(new RealtimeRecipient(Context.ConnectionId, actor)), revision + 1, now);
        if (!await documents.TrySaveAsync(subscription, revision, Context.ConnectionAborted))
            throw new HubException("实时订阅已变更，请重试。");
        var tenants = Context.Items.TryGetValue(SubscriptionKind, out var value) && value is HashSet<Guid> existing ? existing : [];
        tenants.Add(tenantId);
        Context.Items[SubscriptionKind] = tenants;
    }

    public async Task LeaveTenant(Guid tenantId)
    {
        await RemoveAsync(tenantId);
        if (Context.Items.TryGetValue(SubscriptionKind, out var value) && value is HashSet<Guid> tenants) tenants.Remove(tenantId);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue(SubscriptionKind, out var value) && value is HashSet<Guid> tenants)
            foreach (var tenant in tenants) await RemoveAsync(tenant);
        await base.OnDisconnectedAsync(exception);
    }

    private async Task RemoveAsync(Guid tenantId)
    {
        var id = SubscriptionId(Context.ConnectionId, tenantId);
        var current = await documents.FindAsync(tenantId, SubscriptionKind, id);
        if (current is not null) await documents.TryDeleteAsync(tenantId, SubscriptionKind, id, current.Revision);
    }

    private ActorPrincipal GetRequiredActor()
    {
        var principal = Context.User;
        var subject = principal?.FindFirstValue("sub") ?? principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subject)) throw new HubException("登录主体标识缺失。");
        var platformAdministrator = string.Equals(principal?.FindFirstValue("iot_platform_admin"), "true", StringComparison.Ordinal)
            || identityOptions.Value.BootstrapPlatformAdministrators.Contains(subject, StringComparer.Ordinal);
        return new ActorPrincipal(subject, principal?.Identity?.Name, platformAdministrator);
    }

    private static Guid SubscriptionId(string connectionId, Guid tenantId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{connectionId}:{tenantId:N}"))[..16]);
}

public sealed class SignalRPlatformRealtimePublisher(
    IHubContext<PlatformHub> hubContext,
    IServiceScopeFactory scopes,
    TimeProvider clock) : IPlatformRealtimePublisher
{
    public async ValueTask PublishAsync(PlatformRealtimeEvent platformEvent, CancellationToken cancellationToken = default)
    {
        // Unknown event types fail closed; adding a type requires declaring its resource policy.
        Guid deviceId;
        switch (platformEvent.EventType)
        {
            case "telemetry.updated":
            case "device.event.received":
                if (platformEvent.ResourceType != "device") return;
                deviceId = platformEvent.ResourceId;
                break;
            case "command.updated":
            case "alarm.updated":
                if (!platformEvent.Payload.TryGetProperty("deviceId", out var device) || !device.TryGetGuid(out deviceId)) return;
                break;
            default: return;
        }
        if (deviceId == Guid.Empty) return;
        await using var scope = scopes.CreateAsyncScope();
        var documents = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
        var access = scope.ServiceProvider.GetRequiredService<TenantAccessService>();
        var now = clock.GetUtcNow();
        var recipients = new List<string>();
        var allowedActors = new Dictionary<ActorPrincipal, bool>();
        for (var page = 1; ; page++)
        {
            var subscriptions = await documents.QueryAsync(platformEvent.TenantId, PlatformHub.SubscriptionKind,
                new PlatformDocumentQuery(page, 200, State: "Active", DueAfter: now), cancellationToken);
            foreach (var subscription in subscriptions.Items)
            {
                var recipient = DocumentData.Read<RealtimeRecipient>(subscription);
                if (!allowedActors.TryGetValue(recipient.Actor, out var allowed))
                {
                    try
                    {
                        await access.EnsureAuthorizedAsync(recipient.Actor, platformEvent.TenantId, PlatformActions.DevicesRead, "device", deviceId, cancellationToken);
                        await access.EnsureAuthorizedAsync(recipient.Actor, platformEvent.TenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
                        if (platformEvent.EventType == "command.updated")
                            await access.EnsureAuthorizedAsync(recipient.Actor, platformEvent.TenantId, PlatformActions.DevicesRead, "command", platformEvent.ResourceId, cancellationToken);
                        if (platformEvent.EventType == "alarm.updated")
                            await access.EnsureAuthorizedAsync(recipient.Actor, platformEvent.TenantId, PlatformActions.AlarmsRead, "alarm", platformEvent.ResourceId, cancellationToken);
                        allowed = true;
                    }
                    catch (AccessDeniedException) { allowed = false; }
                    catch (ResourceNotFoundException) { allowed = false; }
                    allowedActors[recipient.Actor] = allowed;
                }
                if (allowed) recipients.Add(recipient.ConnectionId);
            }
            if (page * 200 >= subscriptions.Total) break;
        }
        if (recipients.Count > 0)
            await hubContext.Clients.Clients(recipients.Distinct().ToArray()).SendAsync("platformEvent", platformEvent, cancellationToken);
        var expired = await documents.QueryAsync(platformEvent.TenantId, PlatformHub.SubscriptionKind,
            new PlatformDocumentQuery(PageSize: 100, DueBefore: now), cancellationToken);
        foreach (var row in expired.Items) await documents.TryDeleteAsync(row.TenantId, row.Kind, row.Id, row.Revision, cancellationToken);
    }
}
