using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed record CalculationOutcome(string State, string? Code, string? Message, DateTimeOffset EvaluatedAt,
    DateTimeOffset? ObservedAt = null, double? Value = null, string? MessageId = null, long DefinitionVersion = 0,
    int? Samples = null, int? Resets = null, DateTimeOffset? CoverageFrom = null);

internal sealed class CalculationService(IPlatformDocumentStore documents, IDeviceStore devices,
    IProductProfileStore profiles, ILatestDeviceStateStore latest, ITelemetryTimeSeriesStore history,
    TelemetryIngestionService ingestion, DataPipelineDiagnostics diagnostics, TenantAccessService access, TimeProvider time)
{
    internal const string Kind = "calculated-point";
    internal const string StatusKind = "calculated-point-status";

    internal async ValueTask<(Device Device, ProductProfile Profile, PointDefinition Point)> ResolveAsync(Guid tenant, Guid deviceId, string pointId, bool target, CancellationToken ct)
    {
        var device = await devices.FindAsync(tenant, deviceId, ct) ?? throw new ResourceNotFoundException("calculation.device_not_found", "计算设备不存在。");
        if (device.LifecycleStatus != DeviceLifecycleStatus.Active) throw Invalid("计算设备尚未启用。");
        var profile = await profiles.FindAsync(tenant, device.ProductProfileId, ct) ?? throw Invalid("设备产品版本不可用。");
        var point = profile.Properties.FirstOrDefault(p => p.PointId == pointId) ?? throw Invalid("物模型点位不存在。");
        if (point.DataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal) || !point.AccessMode.HasFlag(PointAccessMode.Read)
            || (target ? point.SamplingMode != SamplingMode.Calculated : point.SamplingMode == SamplingMode.Calculated))
            throw Invalid(target ? "输出必须选择物模型中的只读计算点。" : "输入必须选择数值采集点，不能引用其他计算点。");
        return (device, profile, point);
    }

    internal async ValueTask<CalculationOutcome> EvaluateAsync(PlatformDocument row, CancellationToken ct)
    {
        var definition = row.Read<CalculationDefinition>();
        if (!definition.Enabled) throw Invalid("计算点已暂停。");
        if (row.State == "Running" && row.DueAt > time.GetUtcNow()) return new("Running", null, null, time.GetUtcNow(), DefinitionVersion: definition.Version);
        var lease = row with { State = "Running", DueAt = time.GetUtcNow().AddMinutes(1), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() };
        if (!await documents.TrySaveAsync(lease, row.Revision, ct)) return new("Running", null, null, time.GetUtcNow(), DefinitionVersion: definition.Version);
        var capture = diagnostics.Begin("Calculation"); capture.Identify(definition.TenantId, definition.DeviceId, true); capture.Start("Inputs");
        CalculationOutcome outcome;
        try
        {
            // Re-evaluate current authorization: removing the creator's device access also stops computation.
            var actor = new ActorPrincipal(definition.ActorSubjectId, null);
            await access.EnsureAuthorizedAsync(actor, definition.TenantId, PlatformActions.DevicesWrite, "device", definition.DeviceId, ct);
            var target = await ResolveAsync(definition.TenantId, definition.DeviceId, definition.PointId, true, ct);
            if (target.Profile.Id != definition.ProfileId) throw Invalid("输出设备已更换产品版本，请重新保存计算配置。");
            var values = new List<LatestPointValue>();
            foreach (var input in definition.Inputs)
            {
                await access.EnsureAuthorizedAsync(actor, definition.TenantId, PlatformActions.TelemetryRead, "device", input.DeviceId, ct);
                var source = await ResolveAsync(definition.TenantId, input.DeviceId, input.PointId, false, ct);
                if (source.Profile.Id != input.ProfileId) throw Invalid("输入设备已更换产品版本，请重新确认点位。");
                var value = (await latest.GetAsync(definition.TenantId, input.DeviceId, ct)).FirstOrDefault(p => p.PointId == input.PointId);
                if (value is null || value.Quality != TelemetryQuality.Good || value.ObservedAt < time.GetUtcNow().AddSeconds(-definition.MaximumAgeSeconds)
                    || value.ObservedAt > time.GetUtcNow().AddSeconds(60) || value.Value.ValueKind != JsonValueKind.Number)
                    throw new DomainRuleException("calculation.input_not_fresh", "输入点位缺少近期有效数据，请检查设备链路或有效期配置。");
                values.Add(value);
            }
            capture.Complete(output: values.Select(v => new { v.DeviceId, v.PointId, v.ObservedAt, v.MessageId }));
            capture.Start("Calculate"); double result; CounterAggregation? counter = null;
            var now = time.GetUtcNow();
            if (definition.Operation is "CounterDay" or "CounterMonth")
            {
                var input = definition.Inputs[0]; var start = CalculatedValues.PeriodStart(now, definition.TimeZone, definition.Operation == "CounterMonth");
                counter = await history.CounterAsync(new(definition.TenantId, input.DeviceId, input.PointId, start, now.AddTicks(1), 1, ProfileId: input.ProfileId), definition.ResetToZero, ct);
                if (counter.Delta is null || counter.InvalidSamples > 0 || counter.Resets > 0 && !definition.ResetToZero)
                    throw new DomainRuleException("calculation.counter_incomplete", "累计采样不足、包含无效数据或发生未确认的归零，暂不生成结果。");
                result = counter.Delta.Value * definition.Factor + definition.Offset;
            }
            else result = CalculatedValues.Evaluate(definition.Operation, values.Select(v => v.Value.GetDouble()).ToArray(), definition.Factor, definition.Offset);
            if (target.Point.Precision is { } precision) result = Math.Round(result, precision);
            var payload = new Dictionary<string, JsonElement> { [definition.PointId] = JsonSerializer.SerializeToElement(result) };
            ProfilePayloadValidator.ValidatePoints(target.Profile, payload, allowCalculated: true);
            var observedAt = counter is null ? values.Max(v => v.ObservedAt) : now;
            var fingerprint = counter is null ? string.Join('/', values.Select(v => $"{v.DeviceId}/{v.PointId}/{v.MessageId}/{v.ObservedAt:O}"))
                : JsonSerializer.Serialize(new { counter, period = CalculatedValues.PeriodStart(now, definition.TimeZone, definition.Operation == "CounterMonth") });
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint))).ToLowerInvariant()[..24];
            var messageId = $"calc-{definition.Id:N}-{definition.Version}-{digest}";
            capture.Identify(definition.TenantId, definition.DeviceId, true, messageId, messageId, observedAt, 1);
            capture.Complete(input: new { definition.Operation, values = values.Select(v => v.Value), counter }, output: payload);
            var current = await documents.FindAsync(row.TenantId, Kind, row.Id, ct);
            if (current?.Read<CalculationDefinition>().Version != definition.Version || !current.Read<CalculationDefinition>().Enabled) throw Invalid("配置已变化，等待下一次计算。");
            capture.Start("Persist");
            var receipt = await ingestion.IngestAsync(new("1.0", messageId, definition.TenantId, definition.DeviceId, null,
                target.Profile.Id, target.Profile.Version, DeviceMessageKind.Telemetry, DeviceMessageSource.Calculation,
                observedAt, now, null, TelemetryQuality.Good, messageId, payload), ct);
            capture.Complete(receipt.Duplicate ? "Duplicate" : "Succeeded", output: receipt);
            outcome = new("Succeeded", null, null, now, observedAt, result, messageId, definition.Version, counter?.Samples, counter?.Resets, counter?.FirstAt);
        }
        catch (Exception error) when (error is DomainRuleException or ResourceNotFoundException or AccessDeniedException)
        {
            capture.Fail(error);
            outcome = new("Waiting", error is DomainRuleException domain ? domain.ErrorCode : "calculation.access_or_binding_changed", error.Message,
                time.GetUtcNow(), DefinitionVersion: definition.Version);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            capture.Fail(error); outcome = new("Failed", "calculation.store_unavailable", "计算未完成，请检查服务或数据存储。", time.GetUtcNow(), DefinitionVersion: definition.Version);
        }
        var status = await documents.FindAsync(row.TenantId, StatusKind, row.Id, ct);
        await documents.TrySaveAsync(new(row.Id, row.TenantId, StatusKind, row.Name, outcome.State, null, DocumentData.Write(outcome),
            (status?.Revision ?? 0) + 1, time.GetUtcNow(), definition.DeviceId), status?.Revision ?? 0, ct);
        await documents.TrySaveAsync(lease with
        {
            State = "Enabled",
            DueAt = time.GetUtcNow().AddSeconds(definition.IntervalSeconds),
            Revision = lease.Revision + 1,
            UpdatedAt = time.GetUtcNow()
        }, lease.Revision, ct);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try { await capture.SaveAsync(outcome.State == "Succeeded" ? "Stored" : "Failed", timeout.Token); }
        catch (Exception) { /* Observability cannot turn a committed result into a failed calculation. */ }
        return outcome;
    }
    private static DomainRuleException Invalid(string message) => new("calculation.configuration_invalid", message);
}

internal sealed class CalculationWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<CalculationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope(); var documents = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
                var rows = await documents.QueryAsync(null, CalculationService.Kind, new(PageSize: 100, DueBefore: time.GetUtcNow()), stoppingToken);
                foreach (var row in rows.Items) await scope.ServiceProvider.GetRequiredService<CalculationService>().EvaluateAsync(row, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("Calculated points are deferred ({ErrorType}).", error.GetType().Name); }
        }
    }
}
