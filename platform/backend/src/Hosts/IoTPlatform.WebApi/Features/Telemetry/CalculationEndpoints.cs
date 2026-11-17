using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class CalculationEndpoints
{
    public static IEndpointRouteBuilder MapCalculationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/calculated-points").WithTags("Calculated points");
        group.MapGet("/", async (Guid tenantId, Guid deviceId, HttpContext context, IPlatformDocumentStore documents,
            RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, ct);
            var page = await documents.QueryAsync(tenantId, CalculationService.Kind, new(PageSize: 1000, ParentId: deviceId), ct);
            var rows = new List<object>();
            foreach (var row in page.Items)
            {
                var definition = row.Read<CalculationDefinition>();
                foreach (var input in definition.Inputs) await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", input.DeviceId, ct);
                var status = await documents.FindAsync(tenantId, CalculationService.StatusKind, row.Id, ct);
                rows.Add(new { definition, outcome = status?.Read<CalculationOutcome>() });
            }
            return Results.Ok(rows);
        });
        group.MapPut("/", SaveAsync);
        group.MapPost("/{id:guid}/evaluate", async (Guid id, Guid tenantId, HttpContext context, IPlatformDocumentStore documents,
            CalculationService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var row = await RequiredAsync(documents, tenantId, id, ct); var definition = row.Read<CalculationDefinition>();
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", definition.DeviceId, ct);
            foreach (var input in definition.Inputs) await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", input.DeviceId, ct);
            return Results.Ok(await service.EvaluateAsync(row, ct));
        });
        group.MapDelete("/{id:guid}", async (Guid id, Guid tenantId, long expectedVersion, HttpContext context,
            IPlatformDocumentStore documents, RequestSecurityService security, CancellationToken ct) =>
        {
            var row = await RequiredAsync(documents, tenantId, id, ct); var definition = row.Read<CalculationDefinition>();
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", definition.DeviceId, ct);
            if (definition.Version != expectedVersion || !await documents.TryDeleteAsync(tenantId, CalculationService.Kind, id, row.Revision, ct)) throw Conflict();
            var status = await documents.FindAsync(tenantId, CalculationService.StatusKind, id, ct);
            if (status is not null) await documents.TryDeleteAsync(tenantId, CalculationService.StatusKind, id, status.Revision, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, CalculationService.Kind, id, "calculation removed; telemetry history retained", ct);
            return Results.NoContent();
        });
        return endpoints;
    }

    private static async Task<IResult> SaveAsync(SaveRequest request, HttpContext context, IPlatformDocumentStore documents,
        CalculationService service, RequestSecurityService security, TimeProvider time, CancellationToken ct)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "device", request.DeviceId, ct);
        await security.AuthorizeAsync(context, request.TenantId, PlatformActions.TelemetryRead, "device", request.DeviceId, ct);
        if (!CalculatedValues.Operations.Contains(request.Operation) || request.Inputs is null || request.Inputs.Count is < 1 or > 8
            || request.MaximumAgeSeconds is < 1 or > 86400 || request.IntervalSeconds is < 1 or > 3600
            || !double.IsFinite(request.Factor) || !double.IsFinite(request.Offset)) throw Invalid("请核对计算方式、输入、周期和有效期。");
        if ((request.Operation is "Difference" or "Ratio") && request.Inputs.Count != 2
            || (request.Operation is "Linear" or "CounterDay" or "CounterMonth") && request.Inputs.Count != 1) throw Invalid("该计算方式的输入数量不正确。");
        try { TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException) { throw Invalid("请选择有效的时区。"); }
        var target = await service.ResolveAsync(request.TenantId, request.DeviceId, request.PointId, true, ct);
        var inputs = new List<CalculationInput>(); var units = new List<string?>();
        foreach (var input in request.Inputs)
        {
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.TelemetryRead, "device", input.DeviceId, ct);
            var source = await service.ResolveAsync(request.TenantId, input.DeviceId, input.PointId, false, ct);
            inputs.Add(new(input.DeviceId, source.Profile.Id, input.PointId)); units.Add(source.Point.Unit);
        }
        if (inputs.Select(i => (i.DeviceId, i.PointId)).Distinct().Count() != inputs.Count) throw Invalid("同一输入点位不能重复选择。");
        if (request.Operation is "Sum" or "Average" or "Minimum" or "Maximum" or "Difference"
            && units.Distinct(StringComparer.Ordinal).Count() > 1) throw Invalid("此计算方式要求输入点位单位一致。");
        var id = DocumentData.StableId($"calculated-point:{request.TenantId}:{request.DeviceId}:{request.PointId}");
        var current = await documents.FindAsync(request.TenantId, CalculationService.Kind, id, ct);
        if ((current?.Read<CalculationDefinition>().Version ?? 0) != request.ExpectedVersion) throw Conflict();
        if (current is null && (await documents.QueryAsync(request.TenantId, CalculationService.Kind, new(PageSize: 1, ParentId: request.DeviceId), ct)).Total >= 50)
            throw Invalid("每台设备最多配置50个计算点。");
        var definition = new CalculationDefinition(id, request.TenantId, request.DeviceId, target.Profile.Id, request.PointId, request.Operation,
            inputs, request.MaximumAgeSeconds, request.IntervalSeconds, request.Factor, request.Offset, request.TimeZone, request.ResetToZero,
            request.ExpectedVersion + 1, actor.SubjectId, request.Enabled);
        var row = new PlatformDocument(id, request.TenantId, CalculationService.Kind, target.Point.Name, request.Enabled ? "Enabled" : "Paused",
            request.Enabled ? time.GetUtcNow() : null, DocumentData.Write(definition), (current?.Revision ?? 0) + 1, time.GetUtcNow(), request.DeviceId);
        if (!await documents.TrySaveAsync(row, current?.Revision ?? 0, ct)) throw Conflict();
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DevicesWrite, CalculationService.Kind, id, "calculation configuration saved", ct);
        return Results.Ok(definition);
    }
    private static async ValueTask<PlatformDocument> RequiredAsync(IPlatformDocumentStore documents, Guid tenantId, Guid id, CancellationToken ct) =>
        await documents.FindAsync(tenantId, CalculationService.Kind, id, ct) ?? throw new ResourceNotFoundException("calculation.not_found", "计算点不存在。");
    private static DomainRuleException Conflict() => new("calculation.version_conflict", "计算配置已变化，请刷新后重试。");
    private static DomainRuleException Invalid(string message) => new("calculation.configuration_invalid", message);
    internal sealed record InputRequest(Guid DeviceId, string PointId);
    internal sealed record SaveRequest(Guid TenantId, Guid DeviceId, string PointId, string Operation, IReadOnlyList<InputRequest> Inputs,
        int MaximumAgeSeconds = 300, int IntervalSeconds = 10, double Factor = 1, double Offset = 0, string TimeZone = "Asia/Shanghai",
        bool ResetToZero = false, long ExpectedVersion = 0, bool Enabled = true);
}
