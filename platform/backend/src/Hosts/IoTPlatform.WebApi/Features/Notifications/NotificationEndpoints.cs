using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/notifications").WithTags("Notification channels");
        group.MapGet("/providers", async (Guid tenantId, HttpContext context, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, cancellationToken: ct);
            return Results.Ok(NotificationProviderCatalog.Providers);
        });
        group.MapGet("/channels", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, cancellationToken: ct);
            var query = PlatformDocumentQueryParser.Read(context) with { ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, ct) };
            var page = await store.QueryAsync(tenantId, NotificationService.Channels, query, ct);
            return Results.Ok(new { items = page.Items.Select(NotificationService.PublicChannel), page.Total, query.Page, query.PageSize });
        });
        group.MapPost("/channels", async (SaveChannelRequest request, HttpContext context, NotificationService service, RequestSecurityService security, CancellationToken ct) =>
            await SaveAsync(Guid.NewGuid(), request, context, service, security, ct));
        group.MapPut("/channels/{id:guid}", SaveAsync);
        group.MapDelete("/channels/{id:guid}", async (Guid tenantId, Guid id, long expectedRevision, HttpContext context,
            IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, id, ct);
            var row = await store.FindAsync(tenantId, NotificationService.Channels, id, ct) ?? throw new ResourceNotFoundException("notification.not_found", "通知渠道不存在。");
            if (row.Read<NotificationChannel>().Enabled) throw new DomainRuleException("notification.disable_first", "请先停用通知渠道。");
            foreach (var pendingState in new[] { "Pending", "Sending", "Retrying" })
                if ((await store.QueryAsync(tenantId, NotificationService.Deliveries, new(1, 1, State: pendingState, ParentId: id, DataProjection: "None"), ct)).Total > 0)
                    throw new DomainRuleException("notification.channel_has_deliveries", "此渠道仍有投递任务，请等待结果后删除或保留为停用渠道。");
            for (var page = 1; ; page++)
            {
                var scenes = await store.QueryAsync(tenantId, "automation-scene", new(page, 100), ct);
                if (scenes.Items.Any(scene => scene.Data.GetProperty("definition").GetProperty("actions").EnumerateArray()
                    .Any(action => action.TryGetProperty("channelId", out var channel) && channel.ValueKind == JsonValueKind.String && channel.GetGuid() == id)))
                    throw new DomainRuleException("notification.channel_in_use", "场景正在引用此渠道，请先移除对应动作。");
                if (page * 100 >= scenes.Total) break;
            }
            if (!await store.TryDeleteAsync(tenantId, NotificationService.Channels, id, expectedRevision, ct)) throw NotificationService.Conflict();
            return Results.NoContent();
        });
        group.MapPost("/channels/{id:guid}/test", async (Guid id, SendNotificationRequest request, HttpContext context,
            NotificationService service, RequestSecurityService security, CancellationToken ct) =>
        {
            if (request.RequestId == Guid.Empty) throw new DomainRuleException("notification.request_id_required", "测试请求标识无效。");
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, id, ct);
            var row = await service.EnqueueAsync(request.TenantId, id, request.Title, request.Message, actor.SubjectId, "Test", null, request.RequestId.ToString(), ct);
            return Results.Accepted($"/api/v1/notifications/deliveries/{row.Id}?tenantId={request.TenantId}", row);
        });
        group.MapGet("/deliveries", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Deliveries, cancellationToken: ct);
            var query = PlatformDocumentQueryParser.Read(context) with
            {
                ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.IntegrationsManage, NotificationService.Deliveries, ct),
                ExcludedParentIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, ct)
            };
            var page = await store.QueryAsync(tenantId, NotificationService.Deliveries, query, ct);
            return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/deliveries/{id:guid}", async (Guid tenantId, Guid id, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Deliveries, id, ct);
            var row = await store.FindAsync(tenantId, NotificationService.Deliveries, id, ct) ?? throw new ResourceNotFoundException("notification.delivery_not_found", "投递记录不存在。");
            await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, row.ParentId, ct);
            return Results.Ok(row);
        });
        group.MapPost("/deliveries/{id:guid}/retry", async (Guid tenantId, Guid id, long expectedRevision, HttpContext context,
            NotificationService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, NotificationService.Deliveries, id, ct);
            return Results.Ok(await service.RetryAsync(tenantId, id, expectedRevision, actor, ct));
        });
        return endpoints;
    }

    private static async Task<IResult> SaveAsync(Guid id, SaveChannelRequest request, HttpContext context,
        NotificationService service, RequestSecurityService security, CancellationToken ct)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, id, ct);
        var result = await service.SaveAsync(request.TenantId, id, request.ExpectedRevision, request.Name, request.Provider,
            request.Enabled, request.Settings, request.Secrets, request.AlarmEvents ?? [], request.RuleIds ?? [], actor.SubjectId, ct);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.IntegrationsManage, NotificationService.Channels, id, "notification channel saved", ct);
        return Results.Ok(NotificationService.PublicChannel(result));
    }


}

internal sealed record SaveChannelRequest(Guid TenantId, string Name, string Provider, bool Enabled, JsonElement Settings,
    JsonElement? Secrets, long ExpectedRevision, IReadOnlyList<string>? AlarmEvents = null, IReadOnlyList<Guid>? RuleIds = null);
internal sealed record SendNotificationRequest(Guid TenantId, Guid RequestId, string Title, string Message);
