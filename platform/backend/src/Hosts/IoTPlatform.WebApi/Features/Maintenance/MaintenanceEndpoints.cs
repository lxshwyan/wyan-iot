using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Maintenance;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class MaintenanceEndpoints
{
    public static IEndpointRouteBuilder MapMaintenanceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/maintenance").WithTags("Maintenance");
        group.MapGet("/firmware", ListFirmwareAsync).WithName("ListFirmwarePackages");
        group.MapPost("/firmware", CreateFirmwareAsync).WithName("CreateFirmwarePackage");
        group.MapGet("/tasks", ListTasksAsync).WithName("ListMaintenanceTasks");
        group.MapPost("/tasks/ota", CreateOtaTaskAsync).WithName("CreateOtaTask");
        group.MapPost("/tasks/remote-configuration", CreateRemoteConfigurationTaskAsync).WithName("CreateRemoteConfigurationTask");
        group.MapPost("/tasks/{taskId:guid}/start", StartTaskAsync).WithName("StartMaintenanceTask");
        group.MapPost("/tasks/{taskId:guid}/cancel", CancelTaskAsync).WithName("CancelMaintenanceTask");
        return endpoints;
    }

    private static async Task<IResult> ListFirmwareAsync(
        Guid tenantId, HttpContext context, MaintenanceService maintenance, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "firmware-package", cancellationToken: cancellationToken);
        return Results.Ok((await maintenance.ListFirmwareAsync(tenantId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> CreateFirmwareAsync(
        CreateFirmwareRequest request, HttpContext context, MaintenanceService maintenance,
        ProductProfileService products, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "firmware-package", cancellationToken: cancellationToken);
        await products.GetRequiredAsync(request.TenantId, request.ProductProfileId, cancellationToken);
        if (!Uri.TryCreate(request.DownloadUri, UriKind.Absolute, out var uri))
            throw new DomainRuleException("maintenance.firmware_uri_invalid", "固件下载地址无效。");
        var package = await maintenance.CreateFirmwareAsync(request.TenantId, request.ProductProfileId, request.Name, request.Version, uri, request.Sha256, request.SizeBytes, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DevicesWrite, "firmware-package", package.Id, "firmware package registered", cancellationToken);
        return Results.Created($"/api/v1/maintenance/firmware/{package.Id}", ToResponse(package));
    }

    private static async Task<IResult> ListTasksAsync(
        Guid tenantId, HttpContext context, MaintenanceService maintenance, CommandService commands, IPlatformDocumentStore documents,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "maintenance-task", cancellationToken: cancellationToken);
        var tasks = await maintenance.ListTasksAsync(tenantId, cancellationToken);
        var result = new List<object>(tasks.Count);
        foreach (var task in tasks) result.Add(await ToResponseAsync(task, commands, documents, cancellationToken));
        return Results.Ok(result);
    }

    private static async Task<IResult> CreateOtaTaskAsync(
        CreateOtaTaskRequest request, HttpContext context, MaintenanceService maintenance, DeviceService devices,
        ProductProfileService profiles, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.CommandsExecute, "maintenance-task", cancellationToken: cancellationToken);
        if (!string.Equals(request.CommandType, "firmware.update", StringComparison.Ordinal))
            throw new DomainRuleException("maintenance.ota_command_invalid", "OTA 任务必须使用 firmware.update 命令。");
        var package = await maintenance.GetRequiredFirmwareAsync(request.TenantId, request.FirmwarePackageId, cancellationToken);
        var parameters = JsonSerializer.SerializeToElement(new
        {
            packageId = package.Id,
            version = package.Version,
            downloadUri = package.DownloadUri.AbsoluteUri,
            sha256 = package.Sha256,
            sizeBytes = package.SizeBytes,
        });
        await ValidateTaskTargetsAsync(
            request.TenantId,
            request.DeviceIds,
            request.CommandType,
            package.ProductProfileId,
            parameters,
            devices,
            profiles,
            cancellationToken);
        var task = await maintenance.CreateTaskAsync(request.TenantId, MaintenanceTaskKind.Ota, request.Name, package.Id, request.DeviceIds, request.CommandType, parameters, request.MaxConcurrency, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.CommandsExecute, "maintenance-task", task.Id, "OTA task created", cancellationToken);
        return Results.Created($"/api/v1/maintenance/tasks/{task.Id}", ToResponse(task, null));
    }

    private static async Task<IResult> CreateRemoteConfigurationTaskAsync(
        CreateRemoteConfigurationTaskRequest request, HttpContext context, MaintenanceService maintenance,
        DeviceService devices, ProductProfileService profiles, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.CommandsExecute, "maintenance-task", cancellationToken: cancellationToken);
        if (!request.CommandType.StartsWith("configuration.", StringComparison.Ordinal)
            && !request.CommandType.StartsWith("config.", StringComparison.Ordinal))
        {
            throw new DomainRuleException(
                "maintenance.configuration_command_invalid",
                "远程配置任务必须使用 configuration.* 或 config.* 命令。");
        }
        await ValidateTaskTargetsAsync(
            request.TenantId,
            request.DeviceIds,
            request.CommandType,
            null,
            request.Parameters,
            devices,
            profiles,
            cancellationToken);
        var task = await maintenance.CreateTaskAsync(request.TenantId, MaintenanceTaskKind.RemoteConfiguration, request.Name, null, request.DeviceIds, request.CommandType, request.Parameters, request.MaxConcurrency, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.CommandsExecute, "maintenance-task", task.Id, "remote configuration task created", cancellationToken);
        return Results.Created($"/api/v1/maintenance/tasks/{task.Id}", ToResponse(task, null));
    }

    private static async Task<IResult> StartTaskAsync(
        Guid taskId, Guid tenantId, HttpContext context, MaintenanceService maintenance,
        DeviceService devices, ProductProfileService profiles, CommandService commands, IoTPlatform.BuildingBlocks.Application.IPlatformDocumentStore documents,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, cancellationToken);
        var task = await maintenance.GetRequiredTaskAsync(tenantId, taskId, cancellationToken);
        if (await documents.FindAsync(tenantId, MaintenanceRolloutService.Kind, taskId, cancellationToken) is not null)
            throw new DomainRuleException("maintenance.use_rollout", "此任务已进入灰度计划，请从灰度计划操作。");
        if (task.Status != MaintenanceTaskStatus.Draft)
            throw new DomainRuleException("maintenance.task_not_startable", "只有草稿运维任务可以提交。");
        var submissions = new List<SubmitCommand>(task.DeviceIds.Count);
        foreach (var deviceId in task.DeviceIds)
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "device", deviceId, cancellationToken);
            var (device, profile, definition) = await CommandEndpoints.ResolveAsync(tenantId, deviceId, task.CommandType, devices, profiles, cancellationToken);
            if (task.Kind == MaintenanceTaskKind.Ota && task.FirmwarePackageId is { } packageId)
            {
                var package = await maintenance.GetRequiredFirmwareAsync(tenantId, packageId, cancellationToken);
                if (device.ProductProfileId != package.ProductProfileId)
                    throw new DomainRuleException("maintenance.firmware_profile_mismatch", "OTA 目标设备与固件产品模型不匹配。");
            }
            CommandEndpoints.EnsureConfirmation(context, definition);
            submissions.Add(new SubmitCommand(tenantId, device.Id, profile.Id, definition, task.Parameters, $"{task.IdempotencyKey}:{device.Id:N}", context.TraceIdentifier, null));
        }
        var submitted = await commands.SubmitBatchAsync(tenantId, task.CommandType, task.MaxConcurrency, task.IdempotencyKey, submissions, cancellationToken);
        var updated = await maintenance.AttachBatchAsync(tenantId, task.Id, submitted.Task.Id, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, $"maintenance task submitted for {task.DeviceIds.Count} devices", cancellationToken);
        return Results.Accepted($"/api/v1/maintenance/tasks?tenantId={tenantId}", ToResponse(updated, CommandEndpoints.ToResponse(submitted.Task, submitted.Commands)));
    }

    private static async Task<IResult> CancelTaskAsync(
        Guid taskId, Guid tenantId, HttpContext context, MaintenanceService maintenance,
        CommandService commands, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, cancellationToken);
        var current = await maintenance.GetRequiredTaskAsync(tenantId, taskId, cancellationToken);
        object? batch = null;
        if (current.CommandBatchId is { } batchId)
        {
            var cancelled = await commands.CancelBatchAsync(tenantId, batchId, cancellationToken);
            var (_, items) = await commands.GetBatchAsync(tenantId, batchId, cancellationToken);
            batch = CommandEndpoints.ToResponse(cancelled, items);
        }
        var updated = await maintenance.RequestCancellationAsync(tenantId, taskId, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.CommandsExecute, "maintenance-task", taskId, "maintenance task cancellation requested", cancellationToken);
        return Results.Ok(ToResponse(updated, batch));
    }

    private static async ValueTask ValidateTaskTargetsAsync(
        Guid tenantId,
        IReadOnlyList<Guid> deviceIds,
        string commandType,
        Guid? requiredProfileId,
        JsonElement parameters,
        DeviceService devices,
        ProductProfileService profiles,
        CancellationToken cancellationToken)
    {
        if (deviceIds.Count is < 1 or > 10_000 || deviceIds.Distinct().Count() != deviceIds.Count)
            throw new DomainRuleException("maintenance.task_targets_invalid", "运维任务必须包含 1 到 10,000 个不重复设备。");

        Guid? taskProfileId = requiredProfileId;
        foreach (var deviceId in deviceIds)
        {
            var (device, profile, definition) = await CommandEndpoints.ResolveAsync(
                tenantId, deviceId, commandType, devices, profiles, cancellationToken);
            taskProfileId ??= profile.Id;
            if (device.ProductProfileId != taskProfileId)
            {
                throw new DomainRuleException(
                    requiredProfileId is null ? "maintenance.task_profile_mismatch" : "maintenance.firmware_profile_mismatch",
                    requiredProfileId is null ? "同一运维任务的目标设备必须使用同一产品模型。" : "OTA 目标设备与固件产品模型不匹配。");
            }

            ProfileSchemaValidator.EnsureValidInstance(
                definition.InputSchema,
                parameters.GetRawText(),
                "maintenance.parameters_invalid");
        }
    }

    private static async ValueTask<object> ToResponseAsync(MaintenanceTask task, CommandService commands, IPlatformDocumentStore documents, CancellationToken cancellationToken)
    {
        if (task.CommandBatchId is not { } batchId) return ToResponse(task, null, await documents.FindAsync(task.TenantId, MaintenanceRolloutService.Kind, task.Id, cancellationToken));
        var (batch, items) = await commands.GetBatchAsync(task.TenantId, batchId, cancellationToken);
        return ToResponse(task, CommandEndpoints.ToResponse(batch, items));
    }

    private static object ToResponse(FirmwarePackage package) => new
    {
        package.Id,
        package.TenantId,
        package.ProductProfileId,
        package.Name,
        package.Version,
        downloadUri = package.DownloadUri.AbsoluteUri,
        package.Sha256,
        package.SizeBytes,
        package.CreatedAt,
    };

    private static object ToResponse(MaintenanceTask task, object? batch, PlatformDocument? rollout = null) => new
    {
        task.Id,
        task.TenantId,
        kind = task.Kind.ToString(),
        task.Name,
        task.FirmwarePackageId,
        task.DeviceIds,
        targetCount = task.DeviceIds.Count,
        task.CommandType,
        task.Parameters,
        task.MaxConcurrency,
        task.CommandBatchId,
        status = rollout?.State ?? task.Status.ToString(),
        rolloutRevision = rollout?.Revision,
        rollout = rollout is null ? null : new { rollout.Id, rollout.State, confirmed = rollout.Read<MaintenanceRollout>().Targets.Count(target => target.Status is "Confirmed" or "AlreadyCurrent"), failed = rollout.Read<MaintenanceRollout>().Targets.Count(target => target.Status is "Failed" or "TimedOut") },
        task.CreatedAt,
        task.SubmittedAt,
        task.Revision,
        batch,
    };
}

internal sealed record CreateFirmwareRequest(Guid TenantId, Guid ProductProfileId, string Name, string Version, string DownloadUri, string Sha256, long SizeBytes);
internal sealed record CreateOtaTaskRequest(Guid TenantId, string Name, Guid FirmwarePackageId, IReadOnlyList<Guid> DeviceIds, string CommandType = "firmware.update", int MaxConcurrency = 8);
internal sealed record CreateRemoteConfigurationTaskRequest(Guid TenantId, string Name, IReadOnlyList<Guid> DeviceIds, string CommandType, JsonElement Parameters, int MaxConcurrency = 8);
