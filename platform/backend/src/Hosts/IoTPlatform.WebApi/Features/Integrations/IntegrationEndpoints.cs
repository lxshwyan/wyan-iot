using System.Text.Json;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class IntegrationEndpoints
{
    public static IEndpointRouteBuilder MapIntegrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/oauth/token", IssueTokenAsync).WithTags("Integration authentication").AllowAnonymous();

        var management = endpoints.MapGroup("/api/v1/integrations").WithTags("Integrations");
        management.MapPost("/clients", CreateClientAsync);
        management.MapGet("/clients", ListClientsAsync);
        management.MapPost("/clients/{clientId:guid}/revoke", RevokeClientAsync);
        management.MapPost("/webhooks", CreateWebhookAsync);
        management.MapGet("/webhooks", ListWebhooksAsync);
        management.MapGet("/webhook-deliveries", ListDeliveriesAsync);
        management.MapPost("/data-sinks", CreateDataSinkAsync);
        management.MapGet("/data-sinks", ListDataSinksAsync);
        management.MapGet("/data-sink-deliveries", ListDataSinkDeliveriesAsync);

        var external = endpoints.MapGroup("/api/v1/integration").WithTags("Third-party API").AllowAnonymous();
        external.MapGet("/devices/{deviceId:guid}/state", GetLatestAsync);
        external.MapPost("/devices/{deviceId:guid}/commands/{commandType}", SubmitCommandAsync);
        external.MapGet("/commands/{commandId:guid}", GetCommandAsync);
        external.MapPost("/commands/{commandType}/batch", SubmitBatchCommandAsync);
        external.MapGet("/command-batches/{taskId:guid}", GetBatchCommandAsync);
        return endpoints;
    }

    private static async Task<IResult> IssueTokenAsync(HttpContext context, ApiClientService service, CancellationToken cancellationToken)
    {
        if (!context.Request.HasFormContentType)
            throw new IntegrationAuthenticationException("integration.token_request_invalid", "Token request must use application/x-www-form-urlencoded.");
        var form = await context.Request.ReadFormAsync(cancellationToken);
        if (!string.Equals(form["grant_type"], "client_credentials", StringComparison.Ordinal))
            throw new IntegrationAuthenticationException("integration.grant_type_invalid", "Only client_credentials is supported.");
        if (!Guid.TryParse(form["client_id"], out var clientId))
            throw new IntegrationAuthenticationException("integration.client_id_invalid", "client_id is invalid.");
        var scopes = form["scope"].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var issued = await service.IssueTokenAsync(clientId, form["client_secret"].ToString(), scopes, cancellationToken);
        return Results.Ok(new
        {
            access_token = issued.PlainText,
            token_type = "Bearer",
            expires_in = (int)(issued.Token.ExpiresAt - issued.Token.CreatedAt).TotalSeconds,
            scope = string.Join(' ', issued.Token.Scopes.Order(StringComparer.Ordinal))
        });
    }

    private static async Task<IResult> CreateClientAsync(
        CreateApiClientRequest request, HttpContext context, ApiClientService service,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.IntegrationsManage, "api-client", cancellationToken: cancellationToken);
        var issued = await service.CreateAsync(request.TenantId, request.Name, request.Scopes, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.IntegrationsManage, "api-client", issued.Client.Id, "API client created", cancellationToken);
        return Results.Created($"/api/v1/integrations/clients?tenantId={request.TenantId}", ToResponse(issued.Client, issued.Secret));
    }

    private static async Task<IResult> ListClientsAsync(
        Guid tenantId, HttpContext context, ApiClientService service, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, "api-client", cancellationToken: cancellationToken);
        return Results.Ok((await service.ListAsync(tenantId, cancellationToken)).Select(item => ToResponse(item, null)));
    }

    private static async Task<IResult> RevokeClientAsync(
        Guid clientId, Guid tenantId, HttpContext context, ApiClientService service, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, "api-client", clientId, cancellationToken);
        await service.RevokeAsync(tenantId, clientId, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.IntegrationsManage, "api-client", clientId, "API client revoked", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateWebhookAsync(
        CreateWebhookRequest request, HttpContext context, WebhookService service,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.IntegrationsManage, "webhook", cancellationToken: cancellationToken);
        if (!Uri.TryCreate(request.Endpoint, UriKind.Absolute, out var endpoint))
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("webhook.endpoint_invalid", "Webhook endpoint is invalid.");
        var created = await service.CreateAsync(request.TenantId, request.Name, endpoint, request.EventTypes, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.IntegrationsManage, "webhook", created.Subscription.Id, "Webhook created", cancellationToken);
        return Results.Created($"/api/v1/integrations/webhooks?tenantId={request.TenantId}", ToResponse(created.Subscription, created.SigningSecret));
    }

    private static async Task<IResult> ListWebhooksAsync(
        Guid tenantId, HttpContext context, WebhookService service, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, "webhook", cancellationToken: cancellationToken);
        return Results.Ok((await service.ListAsync(tenantId, cancellationToken)).Select(item => ToResponse(item, null)));
    }

    private static async Task<IResult> ListDeliveriesAsync(
        Guid tenantId, string? status, int? limit, HttpContext context, WebhookService service,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.IntegrationsManage, "webhook-delivery", cancellationToken: cancellationToken);
        WebhookDeliveryStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<WebhookDeliveryStatus>(status, true, out var value) || !Enum.IsDefined(value))
                throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("webhook.status_invalid", "Webhook delivery status is invalid.");
            parsed = value;
        }
        return Results.Ok(await service.ListDeliveriesAsync(tenantId, parsed, limit ?? 100, cancellationToken));
    }

    private static async Task<IResult> CreateDataSinkAsync(
        CreateDataSinkRequest request,
        HttpContext context,
        DataSinkService service,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.IntegrationsManage,
            "data-sink", cancellationToken: cancellationToken);
        if (!Enum.TryParse<DataSinkKind>(request.Kind, true, out var kind) || !Enum.IsDefined(kind))
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.kind_invalid", "数据目标类型无效。");
        var created = await service.CreateAsync(
            request.TenantId, request.Name, kind, request.EventTypes, request.Configuration, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.IntegrationsManage,
            "data-sink", created.Id, $"{created.Kind} data sink created", cancellationToken);
        return Results.Created($"/api/v1/integrations/data-sinks?tenantId={request.TenantId}", ToResponse(created));
    }

    private static async Task<IResult> ListDataSinksAsync(
        Guid tenantId,
        HttpContext context,
        DataSinkService service,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(
            context, tenantId, PlatformActions.IntegrationsManage,
            "data-sink", cancellationToken: cancellationToken);
        return Results.Ok((await service.ListAsync(tenantId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> ListDataSinkDeliveriesAsync(
        Guid tenantId,
        string? status,
        int? limit,
        HttpContext context,
        DataSinkService service,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(
            context, tenantId, PlatformActions.IntegrationsManage,
            "data-sink-delivery", cancellationToken: cancellationToken);
        DataSinkDeliveryStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<DataSinkDeliveryStatus>(status, true, out var value) || !Enum.IsDefined(value))
                throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.status_invalid", "数据目标投递状态无效。");
            parsed = value;
        }
        return Results.Ok(await service.ListDeliveriesAsync(tenantId, parsed, limit ?? 100, cancellationToken));
    }

    private static async Task<IResult> GetLatestAsync(
        Guid deviceId, HttpContext context, ApiClientService clients, ILatestDeviceStateStore latest,
        DeviceService devices, CancellationToken cancellationToken)
    {
        var token = await AuthenticateAsync(context, clients, IntegrationScopes.TelemetryRead, cancellationToken);
        await devices.GetRequiredAsync(token.TenantId, deviceId, cancellationToken);
        return Results.Ok(await latest.GetAsync(token.TenantId, deviceId, cancellationToken));
    }

    private static async Task<IResult> SubmitCommandAsync(
        Guid deviceId, string commandType, ExternalCommandRequest request, HttpContext context,
        ApiClientService clients, DeviceService devices, ProductProfileService profiles,
        CommandService commands, IAuditStore audit, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var token = await AuthenticateAsync(context, clients, IntegrationScopes.CommandsExecute, cancellationToken);
        var (device, profile, definition) = await CommandEndpoints.ResolveAsync(token.TenantId, deviceId, commandType, devices, profiles, cancellationToken);
        CommandEndpoints.EnsureConfirmation(context, definition);
        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString().Trim();
        if (idempotencyKey.Length is < 8 or > 200)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("command.idempotency_key_invalid", "Idempotency-Key must contain 8 to 200 characters.");
        var submitted = await commands.SubmitAsync(new SubmitCommand(token.TenantId, device.Id, profile.Id, definition, request.Parameters, idempotencyKey, context.TraceIdentifier, request.ExpiresAt), cancellationToken);
        if (submitted.Created)
            await audit.AppendAsync(AuditEvent.Create(Guid.NewGuid(), token.TenantId, $"api-client:{token.ClientId:N}", PlatformActions.CommandsExecute, "command", submitted.Command.Id, AuditOutcome.Succeeded, context.TraceIdentifier, context.Connection.RemoteIpAddress?.ToString(), "third-party command accepted", timeProvider.GetUtcNow()), cancellationToken);
        return Results.Accepted($"/api/v1/integration/commands/{submitted.Command.Id}", CommandEndpoints.ToResponse(submitted.Command));
    }

    private static async Task<IResult> GetCommandAsync(
        Guid commandId, HttpContext context, ApiClientService clients,
        CommandService commands, CancellationToken cancellationToken)
    {
        var token = await AuthenticateAsync(context, clients, IntegrationScopes.CommandsExecute, cancellationToken);
        return Results.Ok(CommandEndpoints.ToResponse(await commands.GetRequiredAsync(token.TenantId, commandId, cancellationToken)));
    }

    private static async Task<IResult> SubmitBatchCommandAsync(
        string commandType, ExternalBatchCommandRequest request, HttpContext context,
        ApiClientService clients, DeviceService devices, ProductProfileService profiles,
        CommandService commands, IAuditStore audit, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var token = await AuthenticateAsync(context, clients, IntegrationScopes.CommandsExecute, cancellationToken);
        if (request.DeviceIds.Count is < 1 or > 10_000 || request.DeviceIds.Distinct().Count() != request.DeviceIds.Count)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("batch.targets_invalid", "Batch targets must contain 1 to 10,000 unique devices.");
        var rootKey = context.Request.Headers["Idempotency-Key"].ToString().Trim();
        if (rootKey.Length is < 8 or > 200)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("batch.idempotency_key_invalid", "Idempotency-Key must contain 8 to 200 characters.");
        var submissions = new List<SubmitCommand>(request.DeviceIds.Count);
        foreach (var deviceId in request.DeviceIds)
        {
            var (device, profile, definition) = await CommandEndpoints.ResolveAsync(token.TenantId, deviceId, commandType, devices, profiles, cancellationToken);
            CommandEndpoints.EnsureConfirmation(context, definition);
            submissions.Add(new SubmitCommand(
                token.TenantId, device.Id, profile.Id, definition, request.Parameters,
                $"{rootKey}:{device.Id:N}", context.TraceIdentifier, request.ExpiresAt));
        }
        var submitted = await commands.SubmitBatchAsync(
            token.TenantId, commandType, request.MaxConcurrency, rootKey, submissions, cancellationToken);
        if (submitted.Created)
            await audit.AppendAsync(AuditEvent.Create(
                Guid.NewGuid(), token.TenantId, $"api-client:{token.ClientId:N}", PlatformActions.CommandsExecute,
                "command-batch", submitted.Task.Id, AuditOutcome.Succeeded, context.TraceIdentifier,
                context.Connection.RemoteIpAddress?.ToString(), $"third-party batch accepted for {submitted.Commands.Count} devices",
                timeProvider.GetUtcNow()), cancellationToken);
        return Results.Accepted(
            $"/api/v1/integration/command-batches/{submitted.Task.Id}",
            CommandEndpoints.ToResponse(submitted.Task, submitted.Commands));
    }

    private static async Task<IResult> GetBatchCommandAsync(
        Guid taskId, HttpContext context, ApiClientService clients,
        CommandService commands, CancellationToken cancellationToken)
    {
        var token = await AuthenticateAsync(context, clients, IntegrationScopes.CommandsExecute, cancellationToken);
        var result = await commands.GetBatchAsync(token.TenantId, taskId, cancellationToken);
        return Results.Ok(CommandEndpoints.ToResponse(result.Task, result.Commands));
    }

    private static async ValueTask<ApiAccessToken> AuthenticateAsync(HttpContext context, ApiClientService clients, string scope, CancellationToken cancellationToken)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        var token = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization[7..].Trim() : string.Empty;
        return await clients.AuthenticateAsync(token, scope, cancellationToken);
    }

    private static object ToResponse(ApiClient item, string? secret) => new
    {
        item.Id,
        item.TenantId,
        item.Name,
        scopes = item.Scopes.Order(StringComparer.Ordinal),
        status = item.Status.ToString(),
        item.CreatedAt,
        item.RevokedAt,
        secret
    };

    private static object ToResponse(WebhookSubscription item, string? signingSecret) => new
    {
        item.Id,
        item.TenantId,
        item.Name,
        endpoint = item.Endpoint.AbsoluteUri,
        eventTypes = item.EventTypes.Order(StringComparer.Ordinal),
        status = item.Status.ToString(),
        item.CreatedAt,
        signingSecret
    };

    private static object ToResponse(DataSinkSubscription item) => new
    {
        item.Id,
        item.TenantId,
        item.Name,
        kind = item.Kind.ToString(),
        eventTypes = item.EventTypes.Order(StringComparer.Ordinal),
        status = item.Status.ToString(),
        item.CreatedAt
    };
}

internal sealed record CreateApiClientRequest(Guid TenantId, string Name, IReadOnlyList<string> Scopes);
internal sealed record CreateWebhookRequest(Guid TenantId, string Name, string Endpoint, IReadOnlyList<string> EventTypes);
internal sealed record CreateDataSinkRequest(
    Guid TenantId,
    string Name,
    string Kind,
    IReadOnlyList<string> EventTypes,
    JsonElement Configuration);
internal sealed record ExternalCommandRequest(JsonElement Parameters, DateTimeOffset? ExpiresAt);
internal sealed record ExternalBatchCommandRequest(
    IReadOnlyList<Guid> DeviceIds,
    JsonElement Parameters,
    int MaxConcurrency = 8,
    DateTimeOffset? ExpiresAt = null);
