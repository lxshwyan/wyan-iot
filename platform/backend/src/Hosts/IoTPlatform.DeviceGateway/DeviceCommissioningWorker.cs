using System.Diagnostics;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

public sealed class DeviceCommissioningWorker(
    DriverRuntimeManager runtime,
    DeviceDriverCoordinator coordinator,
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<DeviceCommissioningWorker> logger, GatewayExecutionIdentity? identity = null) : BackgroundService
{
    private readonly string _gatewayId = GatewayIdentity.Resolve(configuration);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var run = await scope.ServiceProvider.GetRequiredService<IDeviceCommissioningStore>()
                    .TryClaimNextAsync(_gatewayId, timeProvider.GetUtcNow(), stoppingToken);
                if (run is null)
                {
                    await timer.WaitForNextTickAsync(stoppingToken);
                    continue;
                }
                await ExecuteRunAsync(run, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Device commissioning worker failed before a run could be completed.");
                await timer.WaitForNextTickAsync(stoppingToken);
            }
        }
    }

    private async Task ExecuteRunAsync(DeviceCommissioningRun run, CancellationToken stoppingToken)
    {
        Guid? temporaryInstanceId = null;
        GatewayExecutionLease? temporaryLease = null;
        var currentStage = DeviceCommissioningStageKind.ConfigurationPrecheck;
        var remaining = run.ExpiresAt - timeProvider.GetUtcNow();
        using var timeout = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        var token = linked.Token;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var store = services.GetRequiredService<IDeviceCommissioningStore>();
            var deviceStore = services.GetRequiredService<IDeviceStore>();
            var profileStore = services.GetRequiredService<IProductProfileStore>();

            run = await StartStageAsync(run, currentStage, store, token);
            var device = await deviceStore.FindAsync(run.TenantId, run.DeviceId, token)
                ?? throw new CommissioningStageException(
                    "commissioning.device_not_found", "设备已不存在。", "确认设备未被删除后重新运行现场调试。");
            if (device.ParentDeviceId is not null || device.ConnectionMode != DeviceConnectionMode.DriverManaged)
                throw new CommissioningStageException(
                    "commissioning.driver_managed_required", "设备不再是驱动托管的直连设备。", "检查设备接入模式与父子关系。");
            if (device.LifecycleStatus is not DeviceLifecycleStatus.Provisioning and not DeviceLifecycleStatus.Active)
                throw new CommissioningStageException(
                    "commissioning.device_state_invalid", "设备当前状态不允许现场调试。", "将设备恢复为待启用或已启用状态后重试。");
            var profile = await profileStore.FindAsync(run.TenantId, device.ProductProfileId, token)
                ?? throw new CommissioningStageException(
                    "commissioning.profile_not_found", "设备绑定的 Profile 已不存在。", "重新绑定有效的已发布 Profile。");
            if (!profile.Published)
                throw new CommissioningStageException(
                    "commissioning.profile_not_published", "设备绑定的 Profile 尚未发布。", "发布 Profile 后重新运行现场调试。");
            ProfileSchemaValidator.EnsureValidInstance(
                profile.TransportConfigSchema, device.TransportConfig, "commissioning.transport_config_invalid");
            ProfileSchemaValidator.EnsureValidInstance(
                profile.DeviceConfigSchema, device.DeviceConfig, "commissioning.device_config_invalid");
            var definitions = profile.Properties.ToDictionary(point => point.PointId, StringComparer.Ordinal);
            if (run.PointIds.Any(pointId => !definitions.TryGetValue(pointId, out var point)
                || !point.AccessMode.HasFlag(PointAccessMode.Read)))
                throw new CommissioningStageException(
                    "commissioning.points_changed", "所选点位已从 Profile 删除或不再可读。", "重新选择当前 Profile 中的可读点位。");
            run = await PassStageAsync(run, currentStage, store,
                $"配置完整，{run.PointIds.Count} 个读取点位可用。",
                new { profile.Name, profile.Version, profile.DriverId, readPointCount = run.PointIds.Count }, token);
            await ThrowIfCancelledAsync(run, store, token);

            currentStage = DeviceCommissioningStageKind.DriverResolution;
            run = await StartStageAsync(run, currentStage, store, token);
            var manifest = runtime.ResolveManifest(profile.DriverId, profile.DriverVersionRange);
            run = await PassStageAsync(run, currentStage, store,
                $"已匹配 {manifest.DriverId}@{manifest.Version}。",
                new
                {
                    manifest.DriverId,
                    manifest.Version,
                    manifest.Protocol,
                    manifest.Vendor,
                    manifest.Capabilities,
                    certification = manifest.Certification?.Level,
                }, token);
            await ThrowIfCancelledAsync(run, store, token);

            currentStage = DeviceCommissioningStageKind.Connection;
            run = await StartStageAsync(run, currentStage, store, token);
            if (device.LifecycleStatus == DeviceLifecycleStatus.Active)
                await coordinator.EnsureManagedAsync(device.Id, token);
            var reused = coordinator.TryGetManagedInstance(device.Id, out var instanceId);
            if (!reused)
            {
                if (identity is not null)
                {
                    if (device.LifecycleStatus == DeviceLifecycleStatus.Active)
                        throw new InvalidOperationException("设备正式驱动尚未就绪，请稍后重试。");
                    temporaryLease = await new GatewayOwnershipService(services.GetRequiredService<IPlatformDocumentStore>(), timeProvider,
                        services.GetService<IExecutionLeaseClock>()).AcquireAsync(run.TenantId, run.DeviceId,
                            identity with { SessionId = identity.SessionId + ":" + run.Id.ToString("N"), OfflineLease = TimeSpan.FromSeconds(Math.Max(15, remaining.TotalSeconds + 15)) }, token)
                        ?? throw new InvalidOperationException("采集网关未获设备租约，或其他调试仍在运行。");
                }
                instanceId = run.Id;
                await runtime.StartAsync(manifest.DriverId, manifest.Version, new DriverStartContext(
                    instanceId, device.TenantId, device.Id, device.ExternalId, profile.Id,
                    ParseObject(device.TransportConfig), ParseObject(device.DeviceConfig),
                    definitions.Values.Select(ToDriverPoint).ToArray()), token);
                temporaryInstanceId = instanceId;
            }
            run = await PassStageAsync(run, currentStage, store,
                reused ? "已复用设备正在运行的正式驱动连接。" : "临时驱动连接已建立，任务结束后自动释放。",
                new
                {
                    mode = reused ? "managed" : "temporary",
                    driver = $"{manifest.DriverId}@{manifest.Version}",
                    operationTimeoutMilliseconds = manifest.ResourceLimits.OperationTimeoutMilliseconds,
                }, token);
            await ThrowIfCancelledAsync(run, store, token);

            currentStage = DeviceCommissioningStageKind.Discovery;
            if (manifest.Capabilities.Contains(DriverCapabilities.Discover))
            {
                run = await StartStageAsync(run, currentStage, store, token);
                var discoveryWatch = Stopwatch.StartNew();
                var discovered = await runtime.DiscoverAsync(instanceId, token);
                discoveryWatch.Stop();
                if (services.GetService<DiscoveryCatalog>() is { } catalog)
                    foreach (var candidate in discovered.Take(100))
                        await catalog.ObserveAsync(run.TenantId, run.DeviceId, profile.Id, manifest.DriverId, candidate.ExternalId,
                            candidate.Name, candidate.Kind, candidate.TransportConfig, candidate.DeviceConfig, token);
                var candidates = discovered.Take(100).Select(item => new
                {
                    item.ExternalId,
                    item.Name,
                    item.Kind,
                    item.Metadata,
                }).ToArray();
                run = await PassStageAsync(run, currentStage, store,
                    discovered.Count == 0
                        ? "发现流程执行完成，当前未发现新的设备候选。"
                        : $"发现流程执行完成，找到 {discovered.Count} 个设备候选。",
                    new
                    {
                        durationMilliseconds = Math.Round(discoveryWatch.Elapsed.TotalMilliseconds, 3),
                        count = discovered.Count,
                        truncated = discovered.Count > candidates.Length,
                        candidates,
                    }, token);
            }
            else
            {
                run = await store.SaveAsync(
                    run.SkipStage(currentStage, timeProvider.GetUtcNow(), "该驱动未声明设备发现能力，已跳过。"),
                    _gatewayId,
                    token);
            }
            await ThrowIfCancelledAsync(run, store, token);

            currentStage = DeviceCommissioningStageKind.PointRead;
            run = await StartStageAsync(run, currentStage, store, token);
            var readPoints = run.PointIds.Select(pointId => ToDriverPoint(definitions[pointId])).ToArray();
            var stopwatch = Stopwatch.StartNew();
            var read = await runtime.ReadAsync(instanceId, new DriverReadRequest(readPoints), token);
            stopwatch.Stop();
            var decoded = read.Values.GroupBy(item => item.PointId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last().Value.Clone(), StringComparer.Ordinal);
            var normalized = read.Values.GroupBy(item => item.PointId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => Normalize(definitions[group.Key], group.Last().Value), StringComparer.Ordinal);
            var readEvidence = new
            {
                durationMilliseconds = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3),
                values = decoded,
                normalized,
                qualities = read.Values.ToDictionary(item => item.PointId, item => item.Quality.ToString(), StringComparer.Ordinal),
                requestFrame = DiagnosticSanitizer.FormatFrame(read.RequestFrame),
                responseFrame = DiagnosticSanitizer.FormatFrame(read.ResponseFrame),
            };
            if (!read.Succeeded || run.PointIds.Any(pointId => !decoded.ContainsKey(pointId)))
                throw new CommissioningStageException(
                    read.ErrorCode ?? "commissioning.point_read_failed",
                    read.ErrorMessage ?? "设备未返回全部所选点位。",
                    "核对设备地址、寄存器或 OID、访问权限和网络连通性。",
                    readEvidence);
            run = await PassStageAsync(run, currentStage, store,
                $"真实读取成功，返回 {decoded.Count} 个点位。", readEvidence, token);
            await ThrowIfCancelledAsync(run, store, token);

            if (run.Command is not null)
            {
                var commandRequest = run.Command;
                currentStage = DeviceCommissioningStageKind.CommandRoundtrip;
                run = await StartStageAsync(run, currentStage, store, token);
                if (!reused || device.LifecycleStatus != DeviceLifecycleStatus.Active)
                    throw new CommissioningStageException(
                        "commissioning.command_runtime_unavailable",
                        "正式驱动实例不可用，未执行测试命令。",
                        "先启用设备并确认 Gateway 显示驱动实例 Running，再重试命令回路。");
                var definition = profile.Functions.FirstOrDefault(item => item.FunctionId == commandRequest.CommandType)
                    ?? throw new CommissioningStageException(
                        "commissioning.command_changed", "测试命令已从 Profile 删除。", "重新选择当前 Profile 中的命令。");
                using var parameters = JsonDocument.Parse(commandRequest.ParametersJson);
                var commands = services.GetRequiredService<CommandService>();
                var result = await commands.SubmitAsync(new SubmitCommand(
                    run.TenantId, run.DeviceId, profile.Id, definition, parameters.RootElement.Clone(),
                    $"commissioning:{run.Id:N}", $"commissioning:{run.Id:N}",
                    Minimum(run.ExpiresAt, timeProvider.GetUtcNow().AddMilliseconds(definition.TimeoutMilliseconds))), token);
                run = await store.SaveAsync(run with { CommandId = result.Command.Id }, _gatewayId, token);
                var command = result.Command;
                while (!command.IsTerminal)
                {
                    await Task.Delay(100, token);
                    var latestRun = await store.FindAsync(run.TenantId, run.Id, timeProvider.GetUtcNow(), token)
                        ?? throw new CommissioningStageException(
                            "commissioning.run_not_found", "现场调试记录在执行期间消失。", "检查数据库保留策略与系统时间。");
                    if (latestRun.CancellationRequested)
                    {
                        try { await commands.CancelAsync(run.TenantId, command.Id, token); }
                        catch (DomainRuleException exception) when (exception.ErrorCode == "command.cancel_too_late") { }
                        await store.SaveAsync(latestRun.Cancel(timeProvider.GetUtcNow()), _gatewayId, token);
                        return;
                    }
                    command = await commands.GetRequiredAsync(run.TenantId, command.Id, token);
                }
                var commandEvidence = new
                {
                    command.Id,
                    command.CommandType,
                    status = command.Status.ToString(),
                    command.Output,
                    command.ResultCode,
                    command.ResultMessage,
                    command.AttemptCount,
                    command.CreatedAt,
                    command.DispatchedAt,
                    command.CompletedAt,
                };
                if (command.Status != DeviceCommandStatus.Succeeded)
                    throw new CommissioningStageException(
                        command.ResultCode ?? "commissioning.command_failed",
                        command.ResultMessage ?? $"命令以 {command.Status} 结束。",
                        "查看命令结果、设备回读和同一时间段的诊断 Trace 后修正参数或设备状态。",
                        commandEvidence);
                run = await store.SaveAsync(run.PassStage(currentStage, timeProvider.GetUtcNow(),
                    "命令经正式状态机执行成功，并满足 Profile 定义的成功条件。", commandEvidence, command.Id),
                    _gatewayId, token);
            }

            run = await store.SaveAsync(run.Succeed(timeProvider.GetUtcNow()), _gatewayId, token);
            logger.LogInformation("Commissioning run {RunId} succeeded for device {DeviceId}.", run.Id, run.DeviceId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            await FailAsync(run, currentStage, "commissioning.expired", "现场调试超过允许时长。",
                "检查设备网络与协议参数后重新运行；如设备响应较慢，可选择更长的调试时限。", null);
        }
        catch (CommissioningCancelledException)
        {
            // The cancellation state was already persisted by ThrowIfCancelledAsync.
        }
        catch (CommissioningStageException exception)
        {
            await FailAsync(run, currentStage, exception.Code, exception.Message, exception.Remediation, exception.Evidence);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Commissioning run {RunId} failed at {Stage}.", run.Id, currentStage);
            await FailAsync(run, currentStage, "commissioning.unexpected_error", exception.Message,
                "核对该阶段配置并查看 Gateway 日志中的同一调试任务记录。", null);
        }
        finally
        {
            if (temporaryInstanceId is { } id)
            {
                try
                {
                    await runtime.StopAsync(id, CancellationToken.None);
                    if (temporaryLease is not null)
                    {
                        using var releaseTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await using var releaseScope = scopeFactory.CreateAsyncScope();
                        await new GatewayOwnershipService(releaseScope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>(), timeProvider,
                            releaseScope.ServiceProvider.GetService<IExecutionLeaseClock>()).ReleaseAsync(temporaryLease, releaseTimeout.Token);
                    }
                }
                catch (Exception exception) { logger.LogWarning(exception, "Failed to release temporary commissioning instance {InstanceId}.", id); }
            }
        }
    }

    private async ValueTask<DeviceCommissioningRun> StartStageAsync(
        DeviceCommissioningRun run,
        DeviceCommissioningStageKind stage,
        IDeviceCommissioningStore store,
        CancellationToken cancellationToken)
    {
        await ThrowIfCancelledAsync(run, store, cancellationToken);
        return await store.SaveAsync(run.StartStage(stage, timeProvider.GetUtcNow()), _gatewayId, cancellationToken);
    }

    private async ValueTask<DeviceCommissioningRun> PassStageAsync(
        DeviceCommissioningRun run,
        DeviceCommissioningStageKind stage,
        IDeviceCommissioningStore store,
        string summary,
        object? evidence,
        CancellationToken cancellationToken) =>
        await store.SaveAsync(run.PassStage(stage, timeProvider.GetUtcNow(), summary, evidence), _gatewayId, cancellationToken);

    private async ValueTask ThrowIfCancelledAsync(
        DeviceCommissioningRun run,
        IDeviceCommissioningStore store,
        CancellationToken cancellationToken)
    {
        var current = await store.FindAsync(run.TenantId, run.Id, timeProvider.GetUtcNow(), cancellationToken) ?? run;
        if (!current.CancellationRequested) return;
        await store.SaveAsync(current.Cancel(timeProvider.GetUtcNow()), _gatewayId, cancellationToken);
        throw new CommissioningCancelledException();
    }

    private async Task FailAsync(
        DeviceCommissioningRun run,
        DeviceCommissioningStageKind stage,
        string code,
        string message,
        string remediation,
        object? evidence)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IDeviceCommissioningStore>();
            var current = await store.FindAsync(run.TenantId, run.Id, timeProvider.GetUtcNow()) ?? run;
            if (current.IsTerminal) return;
            current = current.CancellationRequested
                ? current.Cancel(timeProvider.GetUtcNow())
                : current.Fail(stage, timeProvider.GetUtcNow(), code, message, remediation, evidence);
            await store.SaveAsync(current, _gatewayId);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to persist failure for commissioning run {RunId}.", run.Id);
        }
    }

    private static DriverPoint ToDriverPoint(PointDefinition point) =>
        new(point.PointId, point.Address ?? point.PointId, point.DataType.ToString(), point.Length);

    private static JsonElement Normalize(PointDefinition definition, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            var normalized = number * definition.Scale + definition.Offset;
            if (definition.Precision is { } precision) normalized = Math.Round(normalized, precision);
            return JsonSerializer.SerializeToElement(normalized);
        }
        return value.Clone();
    }

    private static JsonElement ParseObject(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static DateTimeOffset Minimum(DateTimeOffset left, DateTimeOffset right) => left <= right ? left : right;

    private sealed class CommissioningCancelledException : Exception;

    private sealed class CommissioningStageException(
        string code,
        string message,
        string remediation,
        object? evidence = null) : Exception(message)
    {
        public string Code { get; } = code;
        public string Remediation { get; } = remediation;
        public object? Evidence { get; } = evidence;
    }
}
