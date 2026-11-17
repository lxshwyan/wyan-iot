using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class TelemetryEndpoints
{
    public static IEndpointRouteBuilder MapTelemetryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/ingress/http", IngestAsync)
            .Accepts<IngestDeviceMessageRequest>("application/json").WithTags("Device ingress").AllowAnonymous();
        endpoints.MapPost("/api/v1/ingress/http/{tenantId:guid}/{deviceId:guid}", IngestAsync)
            .Accepts<IngestDeviceMessageRequest>("application/json").WithTags("Device ingress").AllowAnonymous();

        var group = endpoints.MapGroup("/api/v1/devices/{deviceId:guid}").WithTags("Telemetry");
        group.MapGet("/state", GetLatestAsync).WithName("GetLatestDeviceState");
        group.MapGet("/telemetry", GetHistoryAsync).WithName("GetTelemetryHistory");
        group.MapGet("/telemetry/aggregate", GetAggregatesAsync).WithName("GetTelemetryAggregates");
        group.MapGet("/events", GetEventsAsync).WithName("GetDeviceEvents");
        group.MapGet("/shadow", GetShadowAsync).WithName("GetDeviceShadow");
        group.MapPut("/shadow/desired", SetDesiredShadowAsync).WithName("SetDesiredDeviceShadow");
        return endpoints;
    }

    private static async Task<IResult> IngestAsync(
        HttpContext context, DeviceService devices, ProductProfileService profiles,
        TelemetryIngestionService ingestion, DataPipelineDiagnostics diagnostics,
        TimeProvider timeProvider, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        var capture = diagnostics.Begin("HTTP");
        context.TraceIdentifier = capture.Id.ToString("N");
        context.Items["DeviceIngressTraceId"] = capture.Id;
        context.Response.Headers["X-Ingress-Trace-Id"] = capture.Id.ToString("N");
        var state = "Rejected";
        try
        {
            capture.Complete(output: new { bytes = context.Request.ContentLength });
            var keyId = context.Request.Headers["X-Device-Key-Id"].ToString();
            var authorization = context.Request.Headers.Authorization.ToString();
            var secret = authorization.StartsWith("Device ", StringComparison.OrdinalIgnoreCase)
                ? authorization[7..].Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(secret))
                throw new DeviceAuthenticationException("缺少设备认证信息。");
            Device? routedDevice = null;
            if (Guid.TryParse(context.Request.RouteValues["tenantId"]?.ToString(), out var routedTenant)
                && Guid.TryParse(context.Request.RouteValues["deviceId"]?.ToString(), out var routedId))
            {
                capture.Identify(routedTenant, routedId, false);
                capture.Start("Authenticate");
                routedDevice = await devices.AuthenticateAsync(routedTenant, routedId, keyId, secret, cancellationToken);
                capture.Identify(routedTenant, routedId, true);
                capture.Complete();
            }
            capture.Start("Decode");
            var request = await context.Request.ReadFromJsonAsync<IngestDeviceMessageRequest>(cancellationToken)
                ?? throw new System.Text.Json.JsonException("设备上报必须包含JSON消息。");
            if (routedDevice is not null && (routedDevice.TenantId != request.TenantId || routedDevice.Id != request.DeviceId))
                throw new DomainRuleException("telemetry.route_identity_mismatch", "路由与消息中的设备身份不一致。");
            capture.Identify(request.TenantId, request.DeviceId, routedDevice is not null, request.MessageId,
                request.CorrelationId, request.ObservedAt, request.Payload?.Count ?? 0);
            capture.Complete(input: request.Payload, output: new { request.MessageId, request.ObservedAt });
            capture.Start("Authenticate");
            var device = routedDevice ?? await devices.AuthenticateAsync(request.TenantId, request.DeviceId, keyId, secret, cancellationToken);
            capture.Identify(device.TenantId, device.Id, true, request.MessageId,
                request.CorrelationId, request.ObservedAt, request.Payload?.Count ?? 0);
            capture.Complete();
            capture.Start("Model");
            if (device.ProductProfileId != request.ProfileId)
                throw new DomainRuleException("telemetry.profile_binding_mismatch", "消息Profile与设备当前绑定不一致。");
            var profile = await profiles.GetRequiredAsync(request.TenantId, request.ProfileId, cancellationToken);
            if (profile.Version != request.ProfileVersion || profile.Status is ProfileStatus.Draft or ProfileStatus.Validating)
                throw new DomainRuleException("telemetry.profile_version_mismatch", "消息Profile版本无效或尚未发布。");
            if (request.Payload is null) throw new DomainRuleException("telemetry.payload_invalid", "上报数据必须包含payload对象。 ");
            var kind = ParseEnum<DeviceMessageKind>(request.Kind, "telemetry.kind_invalid");
            ProfilePayloadValidator.ValidateMessage(profile, kind, request.EventType, request.Payload!);
            capture.Complete(output: new { profile.Id, profile.Version });
            var message = new DeviceMessageEnvelope(request.SchemaVersion, request.MessageId,
                request.TenantId, request.DeviceId, request.GatewayId, request.ProfileId, request.ProfileVersion,
                kind, ParseIngressSource(request.Source), request.ObservedAt, timeProvider.GetUtcNow(), request.Sequence,
                ParseEnum<TelemetryQuality>(request.Quality, "telemetry.quality_invalid"),
                string.IsNullOrWhiteSpace(request.CorrelationId) ? context.TraceIdentifier : request.CorrelationId.Trim(),
                request.Payload!, request.EventType);
            capture.Start("Time");
            ingestion.ValidateEnvelope(message);
            capture.Complete(output: new
            {
                message.ObservedAt,
                message.ReceivedAt,
                clockSkewSeconds = (message.ObservedAt - message.ReceivedAt).TotalSeconds
            });
            capture.Start("Persist");
            var receipt = await ingestion.IngestAsync(message, cancellationToken);
            capture.Complete(receipt.Duplicate ? "Duplicate" : receipt.Late ? "Late" : "Succeeded", output: receipt);
            state = receipt.Duplicate ? "Duplicate" : receipt.Late ? "StoredLate" : "Stored";
            capture.Start("Connection");
            await devices.RecordOnlineAsync(request.TenantId, request.DeviceId, $"http:{keyId}", request.ObservedAt, cancellationToken);
            capture.Complete();
            return Results.Accepted(value: ToResponse(receipt));
        }
        catch (System.Text.Json.JsonException exception)
        {
            capture.Fail(exception); state = "Failed";
            throw new DomainRuleException("telemetry.payload_invalid", "上报报文不是有效JSON：" + exception.Message);
        }
        catch (Exception exception)
        {
            capture.Fail(exception);
            state = exception is OperationCanceledException ? "Unknown" : "Failed";
            throw;
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await capture.SaveAsync(state, timeout.Token);
                context.Items["DeviceIngressDiagnostics"] = capture.Recorded ? "Recorded" : "SampledOut";
                context.Response.Headers["X-Ingress-Diagnostics"] = capture.Recorded ? "Recorded" : "SampledOut";
            }
            catch (Exception exception)
            {
                logs.CreateLogger("IoTPlatform.DataPipeline").LogWarning(exception,
                    "Could not save ingress diagnostic {TraceId}.", capture.Id);
            }
        }
    }

    private static async Task<IResult> GetLatestAsync(
        Guid deviceId,
        Guid tenantId,
        HttpContext context,
        DeviceService devices,
        ILatestDeviceStateStore store,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        return Results.Ok((await store.GetAsync(tenantId, deviceId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> GetHistoryAsync(
        Guid deviceId,
        Guid tenantId,
        DateTimeOffset from,
        DateTimeOffset to,
        string? pointId,
        int? limit,
        string? cursor,
        HttpContext context,
        DeviceService devices,
        ITelemetryTimeSeriesStore store,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var page = await store.QueryAsync(new TelemetryHistoryQuery(tenantId, deviceId, pointId, from, to, Math.Clamp(limit ?? 200, 1, 1_000), cursor), cancellationToken);
        return Results.Ok(new { items = page.Items.Select(ToResponse), page.NextCursor, page.HasMore });
    }

    private static async Task<IResult> GetAggregatesAsync(
        Guid deviceId,
        Guid tenantId,
        DateTimeOffset from,
        DateTimeOffset to,
        string pointId,
        int bucketSeconds,
        HttpContext context,
        DeviceService devices,
        ITelemetryTimeSeriesStore store,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var aggregates = await store.AggregateAsync(new TelemetryHistoryQuery(tenantId, deviceId, pointId, from, to, 10_000), TimeSpan.FromSeconds(bucketSeconds), cancellationToken);
        return Results.Ok(aggregates.Select(item => new TelemetryAggregateResponse(item.BucketStart, item.Count, item.Minimum, item.Maximum, item.Average, item.Sum, item.Quality.ToString())));
    }

    private static async Task<IResult> GetEventsAsync(
        Guid deviceId,
        Guid tenantId,
        DateTimeOffset from,
        DateTimeOffset to,
        string? eventType,
        int? limit,
        string? cursor,
        HttpContext context,
        DeviceService devices,
        IDeviceEventStore store,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var page = await store.QueryAsync(
            new DeviceEventQuery(tenantId, deviceId, eventType, from, to, Math.Clamp(limit ?? 200, 1, 1_000), cursor),
            cancellationToken);
        return Results.Ok(new { items = page.Items.Select(ToResponse), page.NextCursor, page.HasMore });
    }

    private static async Task<IResult> GetShadowAsync(
        Guid deviceId,
        Guid tenantId,
        HttpContext context,
        DeviceService devices,
        DeviceShadowService shadows,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        return Results.Ok(ToResponse(await shadows.GetAsync(tenantId, deviceId, cancellationToken)));
    }

    private static async Task<IResult> SetDesiredShadowAsync(
        Guid deviceId,
        Guid tenantId,
        UpdateDesiredShadowRequest request,
        HttpContext context,
        DeviceService devices,
        DeviceShadowService shadows,
        ProductProfileService profiles,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.ShadowWrite, "device", deviceId, cancellationToken);
        var device = await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        var profile = await profiles.GetRequiredAsync(tenantId, device.ProductProfileId, cancellationToken);
        ProfilePayloadValidator.ValidateWritable(profile, request.Values);
        var shadow = await shadows.SetDesiredAsync(tenantId, deviceId, request.ExpectedVersion, request.Values, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.ShadowWrite, "device", deviceId, "desired shadow updated", cancellationToken);
        return Results.Ok(ToResponse(shadow));
    }

    private static T ParseEnum<T>(string value, string code) where T : struct, Enum =>
        Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new DomainRuleException(code, $"Invalid {typeof(T).Name} value.");

    private static DeviceMessageSource ParseIngressSource(string source)
    {
        var parsed = ParseEnum<DeviceMessageSource>(source, "telemetry.source_invalid");
        return parsed is DeviceMessageSource.Device or DeviceMessageSource.Gateway
            ? parsed
            : throw new DomainRuleException("telemetry.source_invalid", "HTTP device ingress only accepts Device or Gateway source.");
    }

    private static IngestionReceiptResponse ToResponse(IngestionReceipt receipt) => new(
        receipt.MessageId,
        receipt.Duplicate ? "Duplicate" : "Accepted",
        receipt.Duplicate,
        receipt.AppliedToLatest,
        receipt.Late,
        receipt.ReceivedAt);

    private static LatestPointValueResponse ToResponse(LatestPointValue value) => new(
        value.TenantId, value.DeviceId, value.PointId, value.Value, value.ObservedAt, value.ReceivedAt,
        value.Sequence, value.Quality.ToString(), value.Source.ToString(), value.MessageId);

    private static TelemetryHistoryItemResponse ToResponse(TelemetryPointSample value) => new(
        value.MessageId, value.TenantId, value.DeviceId, value.PointId, value.Value, value.ObservedAt,
        value.ReceivedAt, value.Sequence, value.Quality.ToString(), value.Source.ToString(), value.Late);

    private static DeviceShadowResponse ToResponse(DeviceShadow shadow) => new(
        shadow.TenantId, shadow.DeviceId, shadow.Desired, shadow.DesiredVersion,
        shadow.Reported, shadow.ReportedVersion, shadow.UpdatedAt);

    private static DeviceEventResponse ToResponse(DeviceEvent item) => new(
        item.MessageId, item.TenantId, item.DeviceId, item.GatewayId, item.ProfileId, item.ProfileVersion,
        item.EventType, item.Payload, item.ObservedAt, item.ReceivedAt, item.Sequence,
        item.Quality.ToString(), item.Source.ToString(), item.CorrelationId);
}
