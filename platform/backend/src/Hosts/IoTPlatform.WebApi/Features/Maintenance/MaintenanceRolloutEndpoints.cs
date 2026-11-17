using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class MaintenanceRolloutEndpoints
{
    public static IEndpointRouteBuilder MapMaintenanceRolloutEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/maintenance/tasks/{taskId:guid}/rollout").WithTags("Verified phased OTA");
        group.MapPost("/", async (Guid taskId, Guid tenantId, RolloutPolicy policy, HttpContext context, MaintenanceRolloutService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, ct);
            var row = await service.StartAsync(tenantId, taskId, policy, actor, context, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, "verified OTA rollout started", ct);
            return Results.Accepted($"/api/v1/maintenance/tasks/{taskId}/rollout?tenantId={tenantId}", row);
        });
        group.MapGet("/", async (Guid taskId, Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "maintenance-task", taskId, ct);
            return Results.Ok(new { rollout = await store.FindAsync(tenantId, MaintenanceRolloutService.Kind, taskId, ct) });
        });
        group.MapPost("/{action}", async (Guid taskId, Guid tenantId, string action, ChangeRolloutRequest request,
            HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, ct);
            var row = await store.FindAsync(tenantId, MaintenanceRolloutService.Kind, taskId, ct) ?? throw new ResourceNotFoundException("maintenance.rollout_not_found", "灰度计划不存在。");
            if (action is not ("resume" or "cancel" or "retry") || action == "resume" && row.State != "Paused"
                || action == "retry" && row.State is not ("Paused" or "CompletedWithFailures") || action == "cancel" && row.State is "Succeeded" or "Cancelled")
                throw new DomainRuleException("maintenance.rollout_action_invalid", "此状态不允许所选操作。");
            var data = row.Read<MaintenanceRollout>();
            // Every resumed or retried device must still be authorized; a role change cannot preserve stale execution rights.
            foreach (var target in data.Targets.Where(target => target.Status is "Pending" or "Preparing" or "Failed" or "TimedOut"))
                await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "device", target.DeviceId, ct);
            var failures = data.Targets.Count(target => target.Status is "Failed" or "TimedOut");
            data = data with
            {
                OwnerSubject = actor.SubjectId,
                CanaryApproved = action != "cancel",
                CanaryCompleted = action != "cancel" || data.CanaryCompleted,
                FailureBaseline = action == "retry" ? 0 : failures,
                Reason = action == "cancel" ? "正在停止未开始的设备项。" : null,
                Targets = action == "retry" ? data.Targets.Select(target => target.Status is "Failed" or "TimedOut" ? target with { Status = "Pending", CommandId = null, StartedAt = null, VerificationDeadline = null, Detail = null, Attempt = target.Attempt + 1 } : target).ToArray() : data.Targets
            };
            var next = row with
            {
                State = action == "cancel" ? "Cancelling" : "Running",
                DueAt = row.DueAt > time.GetUtcNow() ? row.DueAt : time.GetUtcNow(),
                Data = DocumentData.Write(data),
                Revision = request.ExpectedRevision + 1,
                UpdatedAt = time.GetUtcNow()
            };
            if (!await store.TrySaveAsync(next, request.ExpectedRevision, ct)) throw new DomainRuleException("maintenance.rollout_conflict", "计划已变化，请刷新后重试。");
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, "OTA rollout " + action, ct);
            return Results.Ok(next);
        });
        return endpoints;
    }
}
internal sealed record ChangeRolloutRequest(long ExpectedRevision);
