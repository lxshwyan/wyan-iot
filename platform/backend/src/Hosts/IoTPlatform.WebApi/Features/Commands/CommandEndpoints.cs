using IoTPlatform.BuildingBlocks.Contracts.Commands;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class CommandEndpoints
{
    public static IEndpointRouteBuilder MapCommandEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var commands = endpoints.MapGroup("/api/v1/commands").WithTags("Commands");
        commands.MapGet("/", ListAsync).WithName("ListDeviceCommands");
        commands.MapGet("/history", QueryHistoryAsync).WithName("QueryCommandHistory");
        commands.MapPost("/", SubmitAsync).WithName("SubmitDeviceCommand");
        commands.MapGet("/{id:guid}", GetAsync).WithName("GetDeviceCommand");
        commands.MapPost("/{id:guid}/cancel", CancelAsync).WithName("CancelDeviceCommand");

        var batches = endpoints.MapGroup("/api/v1/command-batches").WithTags("Commands");
        batches.MapGet("/", ListBatchesAsync).WithName("ListBatchCommands");
        batches.MapPost("/", SubmitBatchAsync).WithName("SubmitBatchCommand");
        batches.MapGet("/{id:guid}", GetBatchAsync).WithName("GetBatchCommand");
        batches.MapPost("/{id:guid}/cancel", CancelBatchAsync).WithName("CancelBatchCommand");
        return endpoints;
    }

    private static async Task<IResult> QueryHistoryAsync(Guid tenantId, bool? batches, Guid? deviceId, Guid? profileId,
        DateTimeOffset? from, DateTimeOffset? to, string? status, string? search, int? page, int? pageSize,
        HttpContext context, ICommandHistoryStore history, TenantAccessService access, RequestSecurityService security, CancellationToken ct)
    {
        var batch = batches == true;
        var resource = batch ? "command-batch" : "command";
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, resource, cancellationToken: ct);
        if (deviceId.HasValue)
            await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", deviceId, ct);
        var deniedDevices = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", ct);
        var deniedRecords = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, resource, ct);
        var pageNumber = page ?? 1;
        var size = pageSize ?? 20;
        if (size is < 1 or > 200 || pageNumber < 1 || (long)pageNumber * size > int.MaxValue || from > to)
            throw new DomainRuleException("command.history_range_invalid", "分页参数或时间范围无效。");
        var query = new CommandHistoryQuery(tenantId, batch, deviceId, profileId, from, to, status?.Trim() ?? "",
            search?.Trim() ?? "", deniedDevices, deniedRecords, pageNumber, size);
        return Results.Ok(await history.QueryAsync(query, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId,
        Guid? deviceId,
        string? status,
        int? limit,
        HttpContext context,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(
            context,
            tenantId,
            PlatformActions.DevicesRead,
            deviceId is null ? "command" : "device",
            deviceId,
            cancellationToken);
        DeviceCommandStatus? parsed = string.IsNullOrWhiteSpace(status)
            ? null
            : Enum.TryParse<DeviceCommandStatus>(status, true, out var value) && Enum.IsDefined(value)
                ? value
                : throw new DomainRuleException("command.status_invalid", "Command status is invalid.");
        return Results.Ok((await commands.ListAsync(tenantId, deviceId, parsed, limit ?? 200, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> ListBatchesAsync(
        Guid tenantId,
        int? limit,
        HttpContext context,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "command-batch", cancellationToken: cancellationToken);
        var tasks = await commands.ListBatchesAsync(tenantId, limit ?? 100, cancellationToken);
        var responses = new List<BatchCommandResponse>(tasks.Count);
        foreach (var task in tasks)
        {
            var (_, items) = await commands.GetBatchAsync(tenantId, task.Id, cancellationToken);
            responses.Add(ToResponse(task, items));
        }
        return Results.Ok(responses);
    }

    private static async Task<IResult> SubmitAsync(
        SubmitDeviceCommandRequest request,
        HttpContext context,
        DeviceService devices,
        ProductProfileService profiles,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.CommandsExecute, "device", request.DeviceId, cancellationToken);
        var (device, profile, definition) = await ResolveAsync(request.TenantId, request.DeviceId, request.CommandType, devices, profiles, cancellationToken);
        EnsureConfirmation(context, definition);
        var idempotencyKey = RequireIdempotencyKey(context);
        var result = await commands.SubmitAsync(new SubmitCommand(
            request.TenantId, device.Id, profile.Id, definition, request.Parameters, idempotencyKey,
            context.TraceIdentifier, request.ExpiresAt), cancellationToken);
        if (result.Created)
        {
            await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.CommandsExecute,
                "command", result.Command.Id, $"command accepted for device {device.Id}", cancellationToken);
        }
        return Results.Accepted($"/api/v1/commands/{result.Command.Id}?tenantId={request.TenantId}", ToResponse(result.Command));
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        Guid tenantId,
        HttpContext context,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var command = await commands.GetRequiredAsync(tenantId, id, cancellationToken);
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", command.DeviceId, cancellationToken);
        return Results.Ok(ToResponse(command));
    }

    private static async Task<IResult> CancelAsync(
        Guid id,
        Guid tenantId,
        HttpContext context,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var existing = await commands.GetRequiredAsync(tenantId, id, cancellationToken);
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "device", existing.DeviceId, cancellationToken);
        var command = await commands.CancelAsync(tenantId, id, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.CommandsExecute, "command", id, "command cancellation requested", cancellationToken);
        return Results.Ok(ToResponse(command));
    }

    private static async Task<IResult> SubmitBatchAsync(
        SubmitBatchCommandRequest request,
        HttpContext context,
        DeviceService devices,
        ProductProfileService profiles,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        if (request.DeviceIds.Count is < 1 or > 10_000 || request.DeviceIds.Distinct().Count() != request.DeviceIds.Count)
            throw new DomainRuleException("batch.targets_invalid", "Batch targets must contain 1 to 10,000 unique devices.");
        var rootKey = RequireIdempotencyKey(context);
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.CommandsExecute, "command-batch", cancellationToken: cancellationToken);
        var submissions = new List<SubmitCommand>(request.DeviceIds.Count);
        foreach (var deviceId in request.DeviceIds)
        {
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.CommandsExecute, "device", deviceId, cancellationToken);
            var (device, profile, definition) = await ResolveAsync(request.TenantId, deviceId, request.CommandType, devices, profiles, cancellationToken);
            EnsureConfirmation(context, definition);
            submissions.Add(new SubmitCommand(
                request.TenantId, device.Id, profile.Id, definition, request.Parameters,
                $"{rootKey}:{device.Id:N}", context.TraceIdentifier, request.ExpiresAt));
        }
        var result = await commands.SubmitBatchAsync(
            request.TenantId, request.CommandType, request.MaxConcurrency, rootKey, submissions, cancellationToken);
        if (result.Created)
        {
            await security.RecordSucceededAsync(
                context, actor, request.TenantId, PlatformActions.CommandsExecute,
                "command-batch", result.Task.Id, $"batch accepted for {result.Commands.Count} devices", cancellationToken);
        }
        return Results.Accepted(
            $"/api/v1/command-batches/{result.Task.Id}?tenantId={request.TenantId}",
            ToResponse(result.Task, result.Commands));
    }

    private static async Task<IResult> GetBatchAsync(
        Guid id,
        Guid tenantId,
        HttpContext context,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "command-batch", id, cancellationToken);
        var (task, items) = await commands.GetBatchAsync(tenantId, id, cancellationToken);
        return Results.Ok(ToResponse(task, items));
    }

    private static async Task<IResult> CancelBatchAsync(
        Guid id,
        Guid tenantId,
        HttpContext context,
        CommandService commands,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.CommandsExecute, "command-batch", id, cancellationToken);
        var task = await commands.CancelBatchAsync(tenantId, id, cancellationToken);
        var (_, items) = await commands.GetBatchAsync(tenantId, id, cancellationToken);
        return Results.Ok(ToResponse(task, items));
    }

    internal static async ValueTask<(Device Device, ProductProfile Profile, FunctionDefinition Definition)> ResolveAsync(
        Guid tenantId,
        Guid deviceId,
        string commandType,
        DeviceService devices,
        ProductProfileService profiles,
        CancellationToken cancellationToken)
    {
        var device = await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        if (device.LifecycleStatus != DeviceLifecycleStatus.Active)
            throw new DomainRuleException("command.device_not_active", "Only active devices can receive commands.");
        var profile = await profiles.GetRequiredAsync(tenantId, device.ProductProfileId, cancellationToken);
        var definition = profile.Functions.FirstOrDefault(function => function.FunctionId == commandType)
            ?? throw new DomainRuleException("command.not_defined", "Command is not defined by the device profile.");
        return (device, profile, definition);
    }

    internal static void EnsureConfirmation(HttpContext context, FunctionDefinition definition)
    {
        if (definition.RiskLevel is CommandRiskLevel.High or CommandRiskLevel.Critical
            && !string.Equals(context.Request.Headers["X-Control-Confirmation"], definition.FunctionId, StringComparison.Ordinal))
            throw new DomainRuleException("command.confirmation_required", "High-risk command requires an exact X-Control-Confirmation header.");
    }

    private static string RequireIdempotencyKey(HttpContext context)
    {
        var key = context.Request.Headers["Idempotency-Key"].ToString().Trim();
        if (key.Length is < 8 or > 200)
            throw new DomainRuleException("command.idempotency_key_invalid", "Idempotency-Key must contain 8 to 200 characters.");
        return key;
    }

    internal static DeviceCommandResponse ToResponse(DeviceCommand command) => new(
        command.Id, command.TenantId, command.DeviceId, command.ProfileId, command.CommandType,
        command.Status.ToString(), command.SuccessCriterion.ToString(), command.Parameters, command.Output,
        command.ResultCode, command.ResultMessage, command.IdempotencyKey, command.CorrelationId,
        command.AttemptCount, command.MaxAttempts, command.CreatedAt, command.Deadline,
        command.DispatchedAt, command.CompletedAt, command.Revision);

    internal static BatchCommandResponse ToResponse(BatchCommandTask task, IReadOnlyList<DeviceCommand> items)
    {
        var succeeded = items.Count(command => command.Status == DeviceCommandStatus.Succeeded);
        var cancelled = items.Count(command => command.Status == DeviceCommandStatus.Cancelled);
        var failed = items.Count(command => command.IsTerminal && command.Status is not DeviceCommandStatus.Succeeded and not DeviceCommandStatus.Cancelled);
        var running = items.Count(command => !command.IsTerminal && command.Status != DeviceCommandStatus.Accepted);
        var pending = items.Count(command => command.Status == DeviceCommandStatus.Accepted);
        var status = items.All(command => command.IsTerminal)
            ? failed > 0 ? "CompletedWithFailures" : "Completed"
            : task.CancellationRequested ? "Cancelling" : "Running";
        return new BatchCommandResponse(
            task.Id, task.TenantId, task.CommandType, status, items.Count, pending, running,
            succeeded, failed, cancelled, task.MaxConcurrency, task.CreatedAt,
            items.All(command => command.IsTerminal) ? items.Max(command => command.CompletedAt) : null,
            items.Select(ToResponse).ToArray());
    }
}
