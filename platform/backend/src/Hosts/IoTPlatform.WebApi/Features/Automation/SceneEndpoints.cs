using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class SceneEndpoints
{
    public static IEndpointRouteBuilder MapSceneEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/scenes").WithTags("Automation scenes");
        group.MapGet("/", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Scenes, cancellationToken: ct);
            var query = PlatformDocumentQueryParser.Read(context) with { ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.RulesManage, SceneService.Scenes, ct) };
            var page = await store.QueryAsync(tenantId, SceneService.Scenes, query, ct);
            return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/{id:guid}", async (Guid tenantId, Guid id, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Scenes, id, ct);
            return Results.Ok(await RequiredAsync(store, tenantId, id, ct));
        });
        group.MapPost("/", async (SaveSceneRequest request, HttpContext context, SceneService service, RequestSecurityService security, CancellationToken ct) =>
            await SaveAsync(Guid.NewGuid(), request, context, service, security, ct));
        group.MapPut("/{id:guid}", SaveAsync);
        group.MapPost("/preview", async (SaveSceneRequest request, HttpContext context, SceneService service,
            RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.RulesManage, SceneService.Scenes, cancellationToken: ct);
            var definition = request.Definition.Validate();
            await service.ValidateResourcesAsync(request.TenantId, definition, actor, false, ct);
            return Results.Ok(new
            {
                executesActions = false,
                conditions = await service.EvaluateAsync(request.TenantId, definition, actor, ct),
                nextTimes = definition.Trigger == "Schedule" ? SceneClock.Preview(definition.Schedule!, time.GetUtcNow()) : []
            });
        });
        group.MapPost("/{id:guid}/run", async (Guid id, RunSceneRequest request, HttpContext context, SceneService service,
            IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            if (request.RequestId == Guid.Empty) throw new DomainRuleException("scene.request_id_required", "执行请求标识无效。");
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.RulesManage, SceneService.Scenes, id, ct);
            var row = await RequiredAsync(store, request.TenantId, id, ct);
            var run = await service.RunNowAsync(row, actor, request.RequestId.ToString(), ct);
            await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.RulesManage, SceneService.Executions, run.Id, "scene execution queued", ct);
            return Results.Accepted($"/api/v1/scenes/executions/{run.Id}?tenantId={request.TenantId}", run);
        });
        group.MapPost("/{id:guid}/archive", async (Guid id, Guid tenantId, long expectedRevision, HttpContext context,
            IPlatformDocumentStore store, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Scenes, id, ct);
            var row = await RequiredAsync(store, tenantId, id, ct); var state = row.Read<SceneState>();
            if (state.Pending is not null) throw new DomainRuleException("scene.queue_busy", "本次执行正在入队，请稍后归档。");
            var next = row with { State = "Archived", DueAt = null, Data = DocumentData.Write(state with { Enabled = false }), Revision = expectedRevision + 1, UpdatedAt = time.GetUtcNow() };
            if (!await store.TrySaveAsync(next, expectedRevision, ct)) throw SceneService.Conflict();
            return Results.Ok(next);
        });
        group.MapGet("/executions", async (Guid tenantId, Guid? sceneId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Scenes, sceneId, ct);
            var query = PlatformDocumentQueryParser.Read(context) with
            {
                ParentId = sceneId,
                ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.RulesManage, SceneService.Executions, ct),
                ExcludedParentIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.RulesManage, SceneService.Scenes, ct)
            };
            var page = await store.QueryAsync(tenantId, SceneService.Executions, query, ct);
            return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/executions/{id:guid}", async (Guid tenantId, Guid id, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Executions, id, ct);
            var row = await store.FindAsync(tenantId, SceneService.Executions, id, ct) ?? throw new ResourceNotFoundException("scene.execution_not_found", "执行记录不存在。");
            await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Scenes, row.ParentId, ct);
            return Results.Ok(row);
        });
        group.MapPost("/executions/{id:guid}/retry", async (Guid tenantId, Guid id, long expectedRevision, HttpContext context,
            IPlatformDocumentStore store, SceneService service, NotificationService notifications, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Executions, id, ct);
            var row = await store.FindAsync(tenantId, SceneService.Executions, id, ct) ?? throw new ResourceNotFoundException("scene.execution_not_found", "执行记录不存在。");
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, SceneService.Scenes, row.ParentId, ct);
            if (row.State != "Failed") throw new DomainRuleException("scene.retry_invalid", "只有失败的执行可以重试；成功动作会保留。");
            var run = row.Read<SceneExecution>(); await service.ValidateResourcesAsync(tenantId, run.Definition, actor, true, ct);
            var actions = run.Actions.ToArray();
            for (var index = 0; index < actions.Length; index++)
            {
                var action = actions[index];
                if (action.Status is not ("Failed" or "TimedOut" or "Skipped")) continue;
                if (action.Kind == "Notification" && action.ReferenceId is { } reference)
                {
                    var delivery = await store.FindAsync(tenantId, NotificationService.Deliveries, reference, ct);
                    if (delivery is not null)
                    {
                        if (delivery.State == "ProviderAccepted") actions[index] = action with { Status = "ProviderAccepted", Detail = "通知服务商已受理。" };
                        else { await notifications.RetryAsync(tenantId, reference, delivery.Revision, actor, ct); actions[index] = action with { Status = "Queued", Attempt = action.Attempt + 1 }; }
                        continue;
                    }
                }
                actions[index] = action with { Status = "Pending", ReferenceId = null, Detail = null, Attempt = action.Attempt + 1 };
            }
            run = run with { OwnerSubject = actor.SubjectId, Deadline = time.GetUtcNow().AddSeconds(run.Definition.ExecutionTimeoutSeconds), CompletedAt = null, Actions = actions };
            var next = row with { State = "Pending", DueAt = time.GetUtcNow(), Data = DocumentData.Write(run), Revision = expectedRevision + 1, UpdatedAt = time.GetUtcNow() };
            if (!await store.TrySaveAsync(next, expectedRevision, ct)) throw SceneService.Conflict();
            return Results.Ok(next);
        });
        return endpoints;
    }

    private static async Task<IResult> SaveAsync(Guid id, SaveSceneRequest request, HttpContext context,
        SceneService service, RequestSecurityService security, CancellationToken ct)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.RulesManage, SceneService.Scenes, id, ct);
        var result = await service.SaveAsync(request.TenantId, id, request.Definition, request.Enabled, request.ExpectedRevision, actor, ct);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.RulesManage, SceneService.Scenes, id, "scene saved", ct);
        return Results.Ok(result);
    }

    private static async ValueTask<PlatformDocument> RequiredAsync(IPlatformDocumentStore store, Guid tenantId, Guid id, CancellationToken ct) =>
        await store.FindAsync(tenantId, SceneService.Scenes, id, ct) ?? throw new ResourceNotFoundException("scene.not_found", "场景不存在。");
}

internal sealed record SaveSceneRequest(Guid TenantId, SceneDefinition Definition, bool Enabled, long ExpectedRevision);
internal sealed record RunSceneRequest(Guid TenantId, Guid RequestId);
