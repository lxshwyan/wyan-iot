using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed record ShadowParameterResult(string PointId, JsonElement Desired, JsonElement? Actual, string Status, Guid? CommandId, string? Code, string? Quality = null, DateTimeOffset? ObservedAt = null);
internal sealed record ShadowApplication(Guid DeviceId, Guid ProfileId, long DesiredVersion, IReadOnlyDictionary<string, JsonElement> Values,
    IReadOnlyDictionary<string, JsonElement> BeforeValues, string OwnerSubject, DateTimeOffset CreatedAt, DateTimeOffset Deadline,
    string Status, IReadOnlyList<ShadowParameterResult> Results, string? Error = null, Guid? RollbackOf = null);
internal sealed record ApplyShadowRequest(long ExpectedVersion, DateTimeOffset? ExpiresAt = null);
internal sealed record RollbackShadowRequest(long ExpectedVersion);

internal sealed class ShadowApplicationService(IPlatformDocumentStore documents, DeviceService devices, ProductProfileService profiles,
    DeviceShadowService shadows, ILatestDeviceStateStore latest, IDeviceConnectionStateStore connections, CommandService commands,
    ICommandStore commandStore, TenantAccessService access, BackgroundActorResolver actors, TimeProvider clock)
{
    internal const string Kind = "shadow-application";
    internal const string WriteCommand = "platform.property.write";
    public async ValueTask<PlatformDocument> ApplyAsync(Guid tenant, Guid deviceId, ApplyShadowRequest request, string owner,
        CancellationToken ct, Guid? rollbackOf = null)
    {
        var device = await devices.GetRequiredAsync(tenant, deviceId, ct);
        if (device.LifecycleStatus != DeviceLifecycleStatus.Active) throw new DomainRuleException("command.device_not_active", "请先激活设备。");
        var shadow = await shadows.GetAsync(tenant, deviceId, ct);
        if (shadow.DesiredVersion != request.ExpectedVersion) throw new DomainRuleException("shadow.version_conflict", "期望参数已变更，请刷新后重试。");
        if (shadow.Desired.Count is < 1 or > 100) throw new DomainRuleException("shadow.apply_size_invalid", "一次可应用1至100个参数。");
        var profile = await profiles.GetRequiredAsync(tenant, device.ProductProfileId, ct);
        ProfilePayloadValidator.ValidateWritable(profile, shadow.Desired);
        if (shadow.Desired.Keys.Any(key => !profile.Properties.Single(p => p.PointId == key).AccessMode.HasFlag(PointAccessMode.Read)))
            throw new DomainRuleException("shadow.readback_required", "应用状态需要可回读属性；仅写属性请通过设备功能执行。");
        var now = clock.GetUtcNow(); var deadline = request.ExpiresAt ?? now.AddHours(1);
        if (deadline <= now || deadline > now.AddDays(7)) throw new DomainRuleException("shadow.deadline_invalid", "有效期须晚于当前且不超过7天。");
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{deviceId:N}:{shadow.DesiredVersion}"))[..16]);
        var existing = await documents.FindAsync(tenant, Kind, id, ct);
        if (existing is not null) return existing;
        var before = (await latest.GetAsync(tenant, deviceId, ct)).Where(p => shadow.Desired.ContainsKey(p.PointId) && p.Quality == BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Good && p.ObservedAt >= now.AddMinutes(-5) && p.ObservedAt <= now)
            .ToDictionary(p => p.PointId, p => p.Value.Clone());
        var data = new ShadowApplication(deviceId, profile.Id, shadow.DesiredVersion, shadow.Desired, before, owner, now, deadline, "Pending", [], RollbackOf: rollbackOf);
        var row = new PlatformDocument(id, tenant, Kind, "参数应用", data.Status, now, DocumentData.Write(data), 1, now, deviceId);
        if (!await documents.TrySaveAsync(row, 0, ct)) return (await documents.FindAsync(tenant, Kind, id, ct))!;
        return await AdvanceAsync(row, ct);
    }

    public async ValueTask<PlatformDocument> RollbackAsync(Guid tenant, Guid deviceId, Guid id, long expectedVersion, string owner, CancellationToken ct)
    {
        var row = await documents.FindAsync(tenant, Kind, id, ct) ?? throw new ResourceNotFoundException("shadow.application_not_found", "参数应用记录不存在。");
        var data = row.Read<ShadowApplication>();
        if (data.DeviceId != deviceId) throw new ResourceNotFoundException("shadow.application_not_found", "参数应用记录不存在。");
        if (data.BeforeValues.Count != data.Values.Count) throw new DomainRuleException("shadow.rollback_values_unknown", "部分原值没有正常采样，无法安全回滚。");
        var device = await devices.GetRequiredAsync(tenant, deviceId, ct);
        ProfilePayloadValidator.ValidateWritable(await profiles.GetRequiredAsync(tenant, device.ProductProfileId, ct), data.BeforeValues);
        var updated = await shadows.SetDesiredAsync(tenant, deviceId, expectedVersion, data.BeforeValues, ct);
        return await ApplyAsync(tenant, deviceId, new(updated.DesiredVersion), owner, ct, id);
    }

    public async ValueTask<PlatformDocument> AdvanceAsync(PlatformDocument row, CancellationToken ct)
    {
        var data = row.Read<ShadowApplication>(); var now = clock.GetUtcNow();
        var shadow = await shadows.GetAsync(row.TenantId, data.DeviceId, ct);
        var state = data.Status; string? error = null;
        var results = new List<ShadowParameterResult>();
        var currentDevice = await devices.GetRequiredAsync(row.TenantId, data.DeviceId, ct);
        if (shadow.DesiredVersion != data.DesiredVersion || currentDevice.ProductProfileId != data.ProfileId) state = "Superseded";
        else if (now >= data.Deadline && data.Status != "Applied") state = "TimedOut";
        else
        {
            try
            {
                var actor = actors.Resolve(data.OwnerSubject);
                await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.ShadowWrite, "device", data.DeviceId, ct);
                await access.EnsureAuthorizedAsync(actor, row.TenantId, PlatformActions.CommandsExecute, "device", data.DeviceId, ct);
                var values = (await latest.GetAsync(row.TenantId, data.DeviceId, ct)).ToDictionary(p => p.PointId);
                var online = (await connections.FindAsync(row.TenantId, data.DeviceId, ct))?.Connectivity == DeviceConnectivity.Online;
                foreach (var pair in data.Values)
                {
                    var key = $"shadow-{row.Id:N}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pair.Key)))[..16]}";
                    var command = await commandStore.FindByIdempotencyAsync(row.TenantId, key, ct);
                    if (command is null && online)
                    {
                        var definition = new FunctionDefinition(WriteCommand, "设置参数", "{}", CommandRiskLevel.High, "device", 30_000,
                            OfflineCommandPolicy.QueueUntilOnline, true, false, CommandSuccessCriterion.StateConfirmed, $"{pair.Key} == parameters.value");
                        var parameters = JsonSerializer.SerializeToElement(new { pointId = pair.Key, value = pair.Value, desiredVersion = data.DesiredVersion });
                        command = (await commands.SubmitAsync(new(row.TenantId, data.DeviceId, data.ProfileId, definition, parameters, key, row.Id.ToString("N"), data.Deadline < now.AddSeconds(30) ? data.Deadline : now.AddSeconds(30)) { SystemOperation = true }, ct)).Command;
                    }
                    values.TryGetValue(pair.Key, out var actual);
                    var confirmed = command?.Status == DeviceCommandStatus.Succeeded && actual is not null
                        && actual.Quality == BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Good
                        && actual.ObservedAt >= command.CreatedAt && actual.ReceivedAt >= (command.DispatchedAt ?? command.CreatedAt) && Equivalent(actual.Value, pair.Value);
                    var code = command?.ResultCode;
                    if (command?.Status == DeviceCommandStatus.Succeeded && !confirmed)
                        code = actual is null ? "shadow.report_missing" : actual.Quality != BuildingBlocks.Contracts.Telemetry.TelemetryQuality.Good ? "shadow.report_quality"
                            : actual.ObservedAt < command.CreatedAt || actual.ReceivedAt < (command.DispatchedAt ?? command.CreatedAt) ? "shadow.report_stale" : "shadow.value_mismatch";
                    results.Add(new(pair.Key, pair.Value, actual?.Value, confirmed ? "Applied" : command?.IsTerminal == true ? command.Status == DeviceCommandStatus.Succeeded ? "AwaitingReport" : command.Status.ToString() : command?.Status.ToString() ?? "WaitingOnline", command?.Id, code, actual?.Quality.ToString(), actual?.ObservedAt));
                }
                state = results.All(p => p.Status == "Applied") ? "Applied"
                    : results.Any(p => p.Status is "Rejected" or "Failed" or "TimedOut" or "Expired" or "Cancelled") ? "Failed"
                    : results.All(p => p.Status == "WaitingOnline") ? "WaitingOnline" : "Applying";
            }
            catch (AccessDeniedException) { state = "Rejected"; error = "提交账号已无参数或控制权限。"; }
        }
        if (state is "Superseded" or "TimedOut" or "Rejected")
            foreach (var result in data.Results.Where(p => p.CommandId is not null))
            {
                var command = await commandStore.FindAsync(row.TenantId, result.CommandId!.Value, ct);
                if (command is { IsTerminal: false }) await commands.CancelAsync(row.TenantId, command.Id, ct);
            }
        var updatedData = data with { Status = state, Results = results.Count > 0 ? results : data.Results, Error = error };
        var updated = row with { State = state, Data = DocumentData.Write(updatedData), DueAt = state is "WaitingOnline" or "Applying" or "Pending" ? now.AddSeconds(2) : null, Revision = row.Revision + 1, UpdatedAt = now };
        return await documents.TrySaveAsync(updated, row.Revision, ct) ? updated : (await documents.FindAsync(row.TenantId, Kind, row.Id, ct))!;
    }

    private static bool Equivalent(JsonElement left, JsonElement right) => left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number
        ? left.TryGetDecimal(out var a) && right.TryGetDecimal(out var b) && a == b : JsonElement.DeepEquals(left, right);
}

internal static class ShadowApplicationEndpoints
{
    public static IEndpointRouteBuilder MapShadowApplicationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/devices/{deviceId:guid}/shadow").WithTags("Telemetry");
        group.MapGet("/applications", async (Guid tenantId, Guid deviceId, HttpContext context, RequestSecurityService security,
            IPlatformDocumentStore documents, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, ct);
            return Results.Ok((await documents.QueryAsync(tenantId, ShadowApplicationService.Kind, new(PageSize: 100, ParentId: deviceId), ct)).Items);
        });
        group.MapPost("/apply", async (Guid tenantId, Guid deviceId, ApplyShadowRequest request, HttpContext context, RequestSecurityService security,
            ShadowApplicationService service, CancellationToken ct) =>
        {
            var actor = await AuthorizeAsync(tenantId, deviceId, context, security, ct);
            var result = await service.ApplyAsync(tenantId, deviceId, request, actor.SubjectId, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.ShadowWrite, "device", deviceId, "desired parameters queued with readback", ct);
            return Results.Accepted(value: result);
        });
        group.MapPost("/applications/{id:guid}/rollback", async (Guid tenantId, Guid deviceId, Guid id, RollbackShadowRequest request, HttpContext context,
            RequestSecurityService security, ShadowApplicationService service, CancellationToken ct) =>
        {
            var actor = await AuthorizeAsync(tenantId, deviceId, context, security, ct);
            var result = await service.RollbackAsync(tenantId, deviceId, id, request.ExpectedVersion, actor.SubjectId, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.ShadowWrite, "device", deviceId, "parameter rollback queued with readback", ct);
            return Results.Accepted(value: result);
        });
        return endpoints;
    }
    private static async Task<ActorPrincipal> AuthorizeAsync(Guid tenant, Guid device, HttpContext context, RequestSecurityService security, CancellationToken ct)
    {
        var actor = await security.AuthorizeAsync(context, tenant, PlatformActions.ShadowWrite, "device", device, ct);
        await security.AuthorizeAsync(context, tenant, PlatformActions.CommandsExecute, "device", device, ct);
        if (context.Request.Headers["X-Control-Confirmation"] != ShadowApplicationService.WriteCommand)
            throw new DomainRuleException("command.confirmation_required", "应用参数需要确认设备控制。");
        return actor;
    }
}

internal sealed class ShadowApplicationWorker(IServiceScopeFactory scopes, ILogger<ShadowApplicationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var documents = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
                var service = scope.ServiceProvider.GetRequiredService<ShadowApplicationService>();
                var rows = await documents.QueryAsync(null, ShadowApplicationService.Kind, new(PageSize: 100, DueBefore: DateTimeOffset.UtcNow), stoppingToken);
                foreach (var row in rows.Items) await service.AdvanceAsync(row, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("Parameter applications deferred ({ErrorType}).", error.GetType().Name); }
        }
    }
}
