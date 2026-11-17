using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

public sealed class DeviceDriverCoordinator(
    DriverRuntimeManager runtime,
    IServiceScopeFactory scopeFactory,
    BoundedIngestionPipeline ingestion,
    TimeProvider timeProvider,
    ILogger<DeviceDriverCoordinator> logger,
    EdgeConfigurationProvider? configurationProvider = null, EdgeDataStore? edgeStore = null) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, ManagedDriver> _managed = [];
    private readonly ConcurrentDictionary<Guid, GatewayExecutionLease> _pendingReleases = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _reconcile = new(1, 1);
    private HashSet<(Guid TenantId, Guid DeviceId)> _diagnosticTargets = [];

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _lifetime.Token);
        var token = linked.Token;
        // Metadata outages must not hold up physical collection. All control-store I/O has a separate loop.
        var control = RefreshControlAsync(token);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
                await PollDueAsync(timeProvider.GetUtcNow(), token);
        }
        finally
        {
            await linked.CancelAsync();
            try { await control; } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            foreach (var deviceId in _managed.Keys.ToArray())
                await StopAsync(deviceId, CancellationToken.None);
        }
    }

    private async Task RefreshControlAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var nextReconcile = DateTimeOffset.MinValue;
        do
        {
            try
            {
                var now = timeProvider.GetUtcNow();
                if (now >= nextReconcile)
                {
                    await ReconcileAsync(token);
                    nextReconcile = now.AddSeconds(5);
                }
                if (configurationProvider?.Offline != true)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    await RefreshDiagnosticTargetsAsync(now, timeout.Token);
                }
                else DisableRawDiagnostics();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("Gateway control refresh is deferred ({ErrorType}).", error.GetType().Name); DisableRawDiagnostics(); }
        } while (await timer.WaitForNextTickAsync(token));
    }

    private void DisableRawDiagnostics()
    {
        _diagnosticTargets = [];
        foreach (var managed in _managed.Values.Where(value => value.DiagnosticsEnabled))
        { runtime.SetDiagnostics(managed.InstanceId, false); managed.DiagnosticsEnabled = false; }
    }

    public async ValueTask<CommandTransportResult> DispatchAsync(
        DeviceCommand command,
        CancellationToken cancellationToken)
    {
        await using var traceScope = scopeFactory.CreateAsyncScope();
        _managed.TryGetValue(command.DeviceId, out var managed);
        var capture = traceScope.ServiceProvider.GetService<DataPipelineDiagnostics>()?.Begin("DriverCommand", "Downlink", managed?.Manifest.DriverId);
        capture?.Identify(command.TenantId, command.DeviceId, true, command.Id.ToString("N"), command.CorrelationId);
        capture?.Start("Route");
        var traceState = "Failed";
        var stopwatch = Stopwatch.StartNew();
        DriverOperationResult? result = null;
        try
        {
            if (managed is null)
            {
                await ReconcileAsync(cancellationToken);
                if (!_managed.TryGetValue(command.DeviceId, out managed))
                {
                    capture?.Fail("driver.device_offline", "该设备没有运行中的驱动实例。");
                    return Failed("driver.device_offline", "Device does not have a running driver instance.");
                }
            }
            if (configurationProvider is not null && !configurationProvider.CanExecute(managed.Device.Id))
                return Failed("gateway.lease_lost", "采集网关归属已变更。");
            if (managed.ExecutionLease is { } lease)
            {
                var ownership = new GatewayOwnershipService(traceScope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>(), timeProvider, traceScope.ServiceProvider.GetService<IExecutionLeaseClock>());
                if (!await ownership.ValidateAsync(lease, cancellationToken)) return Failed("gateway.lease_lost", "设备控制租约已失效。");
            }
            capture?.Complete(output: new { managed.InstanceId, managed.Manifest.DriverId, managed.Manifest.Version });
            capture?.Start("Send");
            if (command.CommandType == "platform.property.write")
            {
                var pointId = command.Parameters.GetProperty("pointId").GetString() ?? "";
                var supplied = command.Parameters.GetProperty("value");
                var desiredVersion = command.Parameters.GetProperty("desiredVersion").GetInt64();
                var shadow = await traceScope.ServiceProvider.GetRequiredService<IDeviceShadowStore>().FindAsync(command.TenantId, command.DeviceId, cancellationToken);
                if (command.ProfileId != managed.Profile.Id || shadow?.DesiredVersion != desiredVersion
                    || !shadow.Desired.TryGetValue(pointId, out var desired) || !JsonElement.DeepEquals(desired, supplied))
                    return Failed("shadow.version_superseded", "参数版本已变更，旧命令不会写入设备。");
                ProfilePayloadValidator.ValidateWritable(managed.Profile, new Dictionary<string, JsonElement> { [pointId] = supplied });
                var definitions = managed.Profile.Properties.ToDictionary(p => p.PointId, p => new DriverPoint(p.PointId, p.Address ?? p.PointId, p.DataType.ToString(), p.Length)
                { Scale = p.Scale, Offset = p.Offset, Writable = p.AccessMode.HasFlag(PointAccessMode.Write), Minimum = p.Minimum, Maximum = p.Maximum });
                var config = JsonSerializer.SerializeToElement(new
                {
                    functionMappings = new Dictionary<string, object>
                    {
                        [command.CommandType] = new { pointId, valueParameter = "value", valueMode = "Engineering" }
                    }
                });
                var request = new DriverCommandRequest(command.CommandType, command.Parameters, command.IdempotencyKey, command.Deadline);
                if (!DriverFunctionMapping.TryResolve(config, request, definitions, out var point, out var raw, out var error))
                    return Failed("shadow.write_mapping_invalid", error ?? "参数无法换算为设备写入值。");
                result = await runtime.WriteAsync(managed.InstanceId, new DriverWriteRequest([new DriverWriteItem(point!, raw!.Value)]), cancellationToken);
            }
            else result = await runtime.InvokeAsync(managed.InstanceId, new DriverCommandRequest(
                command.CommandType, command.Parameters, command.IdempotencyKey, command.Deadline), cancellationToken);
            stopwatch.Stop();
            capture?.Complete(result.Succeeded ? "Succeeded" : "Failed", input: new
            {
                command.CommandType,
                command.Parameters,
                frame = managed.DiagnosticsEnabled ? DiagnosticSanitizer.FormatFrame(result.RequestFrame) : null
            }, output: new
            {
                result.Output,
                response = managed.DiagnosticsEnabled ? DiagnosticSanitizer.FormatFrame(result.ResponseFrame) : null
            }, code: result.ErrorCode, message: result.ErrorMessage);
            await RecordDiagnosticAsync(managed, DeviceDiagnosticOperationKind.Command, command.Id.ToString("N"), [],
                result.RequestFrame, result.ResponseFrame, new { parameters = command.Parameters, output = result.Output }, result.Output,
                stopwatch.Elapsed.TotalMilliseconds, result.Succeeded, result.ErrorCode, result.ErrorMessage, cancellationToken);
            var stateConfirmed = result.Succeeded;
            var output = new Dictionary<string, JsonElement>(result.Output, StringComparer.Ordinal);
            if (result.Succeeded && command.SuccessCriterion == CommandSuccessCriterion.StateConfirmed)
            {
                capture?.Start("Readback");
                stateConfirmed = await VerifyReadbackAsync(managed, command.Id, command.ReadbackExpression, command.Parameters, output, cancellationToken);
                capture?.Complete(stateConfirmed ? "Succeeded" : "Failed", output: output,
                    code: stateConfirmed ? null : "command.readback_mismatch",
                    message: stateConfirmed ? null : "已收到协议响应，但状态回读没有达到预期。");
            }
            traceState = result.Succeeded && stateConfirmed ? "CommandSucceeded" : "Failed";
            return new CommandTransportResult(result.Succeeded, result.Succeeded, stateConfirmed, output, result.ErrorCode, result.ErrorMessage);
        }
        catch (Exception exception)
        {
            stopwatch.Stop(); capture?.Fail(exception);
            if (result is null && managed is not null)
                await RecordDiagnosticAsync(managed, DeviceDiagnosticOperationKind.Command, command.Id.ToString("N"), [],
                    null, null, command.Parameters, null, stopwatch.Elapsed.TotalMilliseconds,
                    false, "driver.command_exception", exception.Message, cancellationToken);
            throw;
        }
        finally { await SavePipelineAsync(capture, traceState); }
    }

    public async ValueTask EnsureManagedAsync(Guid deviceId, CancellationToken cancellationToken)
    {
        if (_managed.ContainsKey(deviceId)) return;
        await ReconcileAsync(cancellationToken);
    }

    public bool TryGetManagedInstance(Guid deviceId, out Guid instanceId)
    {
        if (_managed.TryGetValue(deviceId, out var managed))
        {
            instanceId = managed.InstanceId;
            return true;
        }
        instanceId = Guid.Empty;
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        foreach (var deviceId in _managed.Keys)
            await StopAsync(deviceId, CancellationToken.None);
        _lifetime.Dispose();
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        await _reconcile.WaitAsync(cancellationToken);
        try
        {
            var active = new HashSet<Guid>();
            var provider = configurationProvider ?? new EdgeConfigurationProvider(scopeFactory, timeProvider,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<EdgeConfigurationProvider>.Instance);
            using (var releaseTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                releaseTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                foreach (var release in _pendingReleases.ToArray())
                {
                    if (releaseTimeout.IsCancellationRequested) break;
                    if (_managed.ContainsKey(release.Key)) { _pendingReleases.TryRemove(release.Key, out _); continue; }
                    try { await provider.ReleaseAsync(release.Value, releaseTimeout.Token); _pendingReleases.TryRemove(release.Key, out _); }
                    catch (Exception error) { logger.LogWarning("Stopped lease release deferred ({ErrorType}).", error.GetType().Name); }
                }
            }
            var snapshot = await provider.ReadAsync(cancellationToken);
            foreach (var device in snapshot?.Devices ?? [])
            {
                if (device.ConnectionMode != DeviceConnectionMode.DriverManaged || device.ParentDeviceId is not null) continue;
                var profile = snapshot!.Profiles.FirstOrDefault(p => p.TenantId == device.TenantId && p.Id == device.ProductProfileId);
                if (profile is null || !profile.Published) continue;
                if (!provider.CanExecute(device.Id)) continue;
                active.Add(device.Id);
                if (_managed.TryGetValue(device.Id, out var current)
                    && current.DeviceRevision == device.Revision && current.ProfileId == profile.Id) { current.ExecutionLease = provider.Lease(device.Id); continue; }
                if (current is not null) await StopAsync(device.Id, cancellationToken, releaseLease: false);
                try { await StartAsync(device, profile, cancellationToken); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    if (provider.Lease(device.Id) is { } failedLease) _pendingReleases[device.Id] = failedLease;
                    logger.LogError("Failed to start device {DeviceId} with {DriverId} ({ErrorType}).", device.Id, profile.DriverId, exception.GetType().Name);
                    await using var failedScope = scopeFactory.CreateAsyncScope();
                    var trace = failedScope.ServiceProvider.GetService<DataPipelineDiagnostics>()?.Begin("Driver", driverId: profile.DriverId);
                    trace?.Identify(device.TenantId, device.Id, true); trace?.Start("Configure"); trace?.Fail(exception);
                    await SavePipelineAsync(trace, "Failed");
                    await MarkOfflineAsync(device, null, cancellationToken);
                }
            }
            foreach (var stale in _managed.Keys.Where(id => !active.Contains(id)).ToArray())
                await StopAsync(stale, cancellationToken);
        }
        finally { _reconcile.Release(); }
    }

    private async Task StartAsync(Device device, ProductProfile profile, CancellationToken cancellationToken)
    {
        var manifest = runtime.ResolveManifest(profile.DriverId, profile.DriverVersionRange);
        var points = profile.Properties
            .Where(point => point.SamplingMode != SamplingMode.Calculated)
            .Select(point => new DriverPoint(point.PointId, point.Address ?? point.PointId, point.DataType.ToString(), point.Length)
            { Scale = point.Scale, Offset = point.Offset, Writable = point.AccessMode.HasFlag(PointAccessMode.Write), Minimum = point.Minimum, Maximum = point.Maximum })
            .ToArray();
        var instanceId = device.Id;
        var context = new DriverStartContext(
            instanceId, device.TenantId, device.Id, device.ExternalId, profile.Id,
            ParseObject(device.TransportConfig), ParseObject(device.DeviceConfig), points);
        await runtime.StartAsync(manifest.DriverId, manifest.Version, context, cancellationToken);
        var pollPoints = profile.Properties
            .Where(point => point.SamplingMode == SamplingMode.Poll)
            .Select(point => new DriverPoint(point.PointId, point.Address ?? point.PointId, point.DataType.ToString(), point.Length)
            { Scale = point.Scale, Offset = point.Offset, Writable = point.AccessMode.HasFlag(PointAccessMode.Write), Minimum = point.Minimum, Maximum = point.Maximum })
            .ToArray();
        var managed = new ManagedDriver(device, profile, manifest, pollPoints) { ExecutionLease = configurationProvider?.Lease(device.Id) };
        if (!_managed.TryAdd(device.Id, managed))
        {
            await runtime.StopAsync(instanceId, cancellationToken);
            return;
        }
        _pendingReleases.TryRemove(device.Id, out _);
        managed.PushTask = ObservePushAsync(managed, _lifetime.Token);
        managed.ConnectionTask = ObserveConnectionChangesAsync(managed, _lifetime.Token);
        managed.DiscoveryTask = ObserveDiscoveriesAsync(managed, _lifetime.Token);
        await MarkOnlineAsync(device, managed.SessionId, timeProvider.GetUtcNow(), cancellationToken);
        logger.LogInformation("Started {DriverId}@{DriverVersion} for device {DeviceId}.", manifest.DriverId, manifest.Version, device.Id);
    }

    private async Task StopAsync(Guid deviceId, CancellationToken cancellationToken, bool releaseLease = true)
    {
        if (!_managed.TryRemove(deviceId, out var managed)) return;
        await runtime.StopAsync(managed.InstanceId, cancellationToken);
        if (releaseLease && configurationProvider is not null && managed.ExecutionLease is not null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromSeconds(1));
            _pendingReleases[deviceId] = managed.ExecutionLease;
            try { await configurationProvider.ReleaseAsync(managed.ExecutionLease, timeout.Token); _pendingReleases.TryRemove(deviceId, out _); }
            catch (Exception error) { logger.LogWarning("Stopped driver lease release deferred ({ErrorType}).", error.GetType().Name); }
        }
        await MarkOfflineAsync(managed.Device, managed.SessionId, cancellationToken);
        foreach (var observer in new[] { managed.PushTask, managed.ConnectionTask, managed.DiscoveryTask })
        {
            if (observer is null) continue;
            try { await observer.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken); }
            catch (Exception exception) when (exception is TimeoutException or OperationCanceledException) { }
        }
    }

    private async Task PollDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = _managed.Values.Where(item => item.PollPoints.Count > 0 && (configurationProvider?.CanExecute(item.Device.Id) ?? true) && item.TryBeginPoll(now)).ToArray();
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = cancellationToken }, async (managed, token) =>
        {
            var stopwatch = Stopwatch.StartNew();
            await using var traceScope = scopeFactory.CreateAsyncScope();
            var capture = traceScope.ServiceProvider.GetService<DataPipelineDiagnostics>()?.Begin("Driver", driverId: managed.Manifest.DriverId);
            capture?.Identify(managed.Device.TenantId, managed.Device.Id, true);
            capture?.Start("Collect");
            var traceState = "Failed";
            var traceFailed = false;
            DriverReadResult? result = null;
            var duePoints = managed.Schedule.Due(managed.PollPoints, now);
            using var leaseTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (managed.ExecutionLease is { } executionLease)
            { var remaining = executionLease.LocalExpiresAt - timeProvider.GetUtcNow(); leaseTimeout.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero); }
            var readToken = leaseTimeout.Token;
            try
            {
                result = await runtime.ReadAsync(managed.InstanceId, new DriverReadRequest(duePoints), readToken);
                stopwatch.Stop();
                var transformed = result.Succeeded ? Normalize(managed.Profile, result.Values) : null;
                await RecordDiagnosticAsync(
                    managed, DeviceDiagnosticOperationKind.Poll, null,
                    duePoints.Select(point => point.PointId).ToArray(),
                    result.RequestFrame, result.ResponseFrame, ToValueMap(result.Values), transformed,
                    stopwatch.Elapsed.TotalMilliseconds, result.Succeeded,
                    result.ErrorCode, result.ErrorMessage, token);
                if (!result.Succeeded)
                {
                    capture?.Fail(result.ErrorCode ?? "driver.poll_failed", result.ErrorMessage ?? "设备读取失败。");
                    traceFailed = true;
                    throw new IOException(result.ErrorMessage ?? result.ErrorCode ?? "Driver poll failed.");
                }
                capture?.Complete(output: new
                {
                    request = managed.DiagnosticsEnabled ? DiagnosticSanitizer.FormatFrame(result.RequestFrame) : null,
                    response = managed.DiagnosticsEnabled ? DiagnosticSanitizer.FormatFrame(result.ResponseFrame) : null,
                    points = result.Values.Count
                });
                traceState = await PublishValuesAsync(managed, managed.Device.Id, result.Values, null, null, token, capture);
                await MarkOnlineAsync(managed.Device, managed.SessionId, result.Values.Select(value => value.ObservedAt).DefaultIfEmpty(timeProvider.GetUtcNow()).Max(), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                stopwatch.Stop();
                if (result is null)
                {
                    await RecordDiagnosticAsync(
                        managed, DeviceDiagnosticOperationKind.Poll, null,
                        duePoints.Select(point => point.PointId).ToArray(),
                        null, null, null, null, stopwatch.Elapsed.TotalMilliseconds,
                        false, "driver.poll_exception", exception.Message, token);
                }
                if (!traceFailed) capture?.Fail(exception);
                logger.LogWarning(exception, "Driver data processing failed for device {DeviceId}.", managed.Device.Id);
                if (result?.Succeeded != true) await MarkOfflineAsync(managed.Device, managed.SessionId, token);
            }
            finally
            {
                managed.EndPoll(duePoints, result, timeProvider.GetUtcNow());
                await SavePipelineAsync(capture, traceState);
            }
        });
    }

    private async Task ObservePushAsync(ManagedDriver managed, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in runtime.ReadPushMessagesAsync(managed.InstanceId, cancellationToken))
            {
                try
                {
                    await PublishValuesAsync(managed, message.DeviceId, message.Values, message.EventType, message.EventPayload, cancellationToken, sourceMessageId: message.MessageId);
                    await MarkOnlineAsync(managed.Device, managed.SessionId, message.ReceivedAt, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception error) { logger.LogWarning("Push message for {DeviceId} failed ({ErrorType}); later messages will still be processed.", managed.Device.Id, error.GetType().Name); }

            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { logger.LogError(exception, "Driver push consumer failed for device {DeviceId}.", managed.Device.Id); }
    }

    private async Task ObserveConnectionChangesAsync(ManagedDriver managed, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var change in runtime.ReadConnectionChangesAsync(managed.InstanceId, cancellationToken))
            {
                if (change.Status == DriverConnectionStatus.Online)
                    await MarkOnlineAsync(managed.Device, managed.SessionId, change.OccurredAt, cancellationToken);
                else if (change.Status is DriverConnectionStatus.Offline or DriverConnectionStatus.Faulted)
                    await MarkOfflineAsync(managed.Device, managed.SessionId, cancellationToken);

                if (change.Status == DriverConnectionStatus.Faulted)
                    logger.LogWarning(
                        "Driver reported a fault for device {DeviceId}: {Reason}",
                        managed.Device.Id,
                        change.Reason ?? "unspecified");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { logger.LogError(exception, "Driver connection-state consumer failed for device {DeviceId}.", managed.Device.Id); }
    }

    private async Task ObserveDiscoveriesAsync(ManagedDriver managed, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var discovered in runtime.ReadDiscoveredDevicesAsync(managed.InstanceId, cancellationToken))
            {
                managed.RecordDiscovery(discovered);
                if (configurationProvider?.Offline != true)
                {
                    try
                    {
                        await using var scope = scopeFactory.CreateAsyncScope();
                        if (scope.ServiceProvider.GetService<DiscoveryCatalog>() is { } catalog)
                            await catalog.ObserveAsync(managed.Device.TenantId, managed.Device.Id, managed.Profile.Id, managed.Manifest.DriverId,
                                discovered.ExternalId, discovered.Name, discovered.Kind, discovered.TransportConfig, discovered.DeviceConfig, cancellationToken);
                    }
                    catch (Exception error) { logger.LogWarning("Discovered device candidate could not be saved ({ErrorType}).", error.GetType().Name); }
                }
                logger.LogInformation(
                    "Driver for device {DeviceId} discovered candidate {ExternalId} ({Name}).",
                    managed.Device.Id,
                    discovered.ExternalId,
                    discovered.Name);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { logger.LogError(exception, "Driver discovery consumer failed for device {DeviceId}.", managed.Device.Id); }
    }

    private async ValueTask<string> PublishValuesAsync(
        ManagedDriver managed,
        Guid targetDeviceId,
        IReadOnlyList<DriverValue> values,
        string? eventType,
        JsonElement? eventPayload,
        CancellationToken cancellationToken, DataPipelineCapture? capture = null, string source = "DriverPush", string? correlationId = null, string? sourceMessageId = null)
    {
        if (configurationProvider is not null && (!configurationProvider.CanExecute(managed.Device.Id)
            || !_managed.TryGetValue(managed.Device.Id, out var active) || !ReferenceEquals(active, managed))) return "LeaseLost";
        await using var traceScope = scopeFactory.CreateAsyncScope();
        var ownsCapture = capture is null;
        capture ??= traceScope.ServiceProvider.GetService<DataPipelineDiagnostics>()?.Begin(source, driverId: managed.Manifest.DriverId);
        var state = "Failed";
        try
        {
            capture?.Identify(managed.Device.TenantId, managed.Device.Id, true);
            capture?.Start("Route");
            var targetDevice = managed.Device;
            var targetProfile = managed.Profile;
            if (targetDeviceId != managed.Device.Id)
            {
                if (configurationProvider is not null)
                {
                    targetDevice = configurationProvider.FindDevice(managed.Device.TenantId, targetDeviceId)
                        ?? throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("driver.child_not_registered", "驱动上报的子设备尚未录入或已停用。");
                    targetProfile = configurationProvider.FindProfile(managed.Device.TenantId, targetDevice.ProductProfileId)
                        ?? throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("driver.child_profile_unavailable", "子设备产品版本不可用。");
                }
                else
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    targetDevice = await scope.ServiceProvider.GetRequiredService<IDeviceStore>()
                        .FindAsync(managed.Device.TenantId, targetDeviceId, cancellationToken)
                        ?? throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("driver.child_not_registered", "驱动上报的子设备尚未录入。");
                    targetProfile = await scope.ServiceProvider.GetRequiredService<IProductProfileStore>()
                        .FindAsync(managed.Device.TenantId, targetDevice.ProductProfileId, cancellationToken)
                        ?? throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("driver.child_profile_unavailable", "子设备产品版本不可用。");
                }
            }
            capture?.Complete();
            if (ownsCapture) { capture?.Start("Collect"); capture?.Complete(output: ToValueMap(values)); }
            capture?.Start("Map");
            values = values.GroupBy(v => v.PointId).Select(g => g.Last()).ToArray();
            var payload = eventType is null ? Normalize(targetProfile, values) : NormalizeEventPayload(eventPayload, values);
            if (payload.Count == 0) return "Empty";
            var metadata = eventType is null ? managed.Samples.Prepare(targetDeviceId, targetProfile, values, payload) : null;
            var observedAt = values.Select(value => value.ObservedAt).DefaultIfEmpty(timeProvider.GetUtcNow()).Max();
            var sequence = values.Select(value => value.Sequence).Where(value => value.HasValue).Select(value => value!.Value).DefaultIfEmpty().Max();
            var hasSequence = values.Any(value => value.Sequence.HasValue);
            var messageId = eventType is null
                ? $"driver-{managed.Device.Id:N}-{targetDeviceId:N}-{observedAt.UtcTicks}-{(hasSequence ? sequence : 0)}"
                : $"driver-event-{managed.Device.Id:N}-{targetDeviceId:N}-{observedAt.UtcTicks}-{eventType}";
            messageId += "-" + DriverSamplePolicy.Fingerprint(targetProfile.Id, payload, metadata, sourceMessageId);
            capture?.Identify(managed.Device.TenantId, targetDeviceId, true, messageId, correlationId ?? messageId, observedAt, payload.Count);
            capture?.Complete(input: ToValueMap(values), output: payload);
            if (ownsCapture && source == "DriverPush") await RecordDiagnosticAsync(managed, DeviceDiagnosticOperationKind.Push,
                messageId, values.Select(v => v.PointId).ToArray(), null, null, ToValueMap(values), payload, 0, true, null, null, cancellationToken);
            var message = new DeviceMessageEnvelope("1.0", messageId, managed.Device.TenantId, targetDeviceId,
                targetDeviceId == managed.Device.Id ? null : managed.Device.Id, targetProfile.Id, targetProfile.Version,
                eventType is null ? DeviceMessageKind.Telemetry : DeviceMessageKind.Event, DeviceMessageSource.Driver,
                observedAt, timeProvider.GetUtcNow(), hasSequence ? sequence : null, MapQuality(values), correlationId ?? messageId, payload, eventType)
            { PointMetadata = metadata };
            capture?.Start("Model");
            ProfilePayloadValidator.ValidateMessage(targetProfile, message.Kind, message.EventType, message.Payload, metadata);
            capture?.Complete(output: new { targetProfile.Id, targetProfile.Version });
            capture?.Start("Time");
            traceScope.ServiceProvider.GetRequiredService<TelemetryIngestionService>().ValidateEnvelope(message);
            capture?.Complete(output: new
            {
                observedAt,
                message.ReceivedAt,
                clockSkewSeconds = (observedAt - message.ReceivedAt).TotalSeconds
            });
            capture?.Start("Queue");
            if (edgeStore is not null)
            {
                edgeStore.Enqueue(message, capture?.Snapshot("Buffered"));
                if (metadata is not null) managed.Samples.Commit(targetDeviceId, payload, metadata);
                capture?.Complete("Buffered", output: new { durable = true, message.MessageId });
                return state = "Buffered";
            }
            var receipt = await ingestion.SubmitWithReceiptAsync(message, cancellationToken, () =>
            {
                capture?.Complete(); capture?.Start("Persist");
            });
            if (metadata is not null) managed.Samples.Commit(targetDeviceId, payload, metadata);
            capture?.Complete(receipt?.Duplicate == true ? "Duplicate" : receipt?.Late == true ? "Late" : "Succeeded", output: receipt);
            state = receipt?.Duplicate == true ? "Duplicate" : receipt?.Late == true ? "StoredLate" : "Stored";
            return state;
        }
        catch (Exception exception) { if (ownsCapture) capture?.Fail(exception); throw; }
        finally { if (ownsCapture) await SavePipelineAsync(capture, state); }
    }

    private async ValueTask SavePipelineAsync(DataPipelineCapture? capture, string state)
    {
        if (capture is null) return;
        if (configurationProvider?.Offline == true)
        {
            if (state != "Buffered") SaveLocalDiagnostic(capture, state);
            return;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try { await capture.SaveAsync(state, timeout.Token); }
        catch (Exception error)
        {
            logger.LogWarning("Data pipeline trace {TraceId} could not be uploaded ({ErrorType}).", capture.Id, error.GetType().Name);
            if (state != "Buffered") SaveLocalDiagnostic(capture, state);
        }
    }

    private void SaveLocalDiagnostic(DataPipelineCapture capture, string state)
    {
        try { edgeStore?.SaveDiagnostic(capture.Snapshot(state)); }
        catch (Exception error) { logger.LogError("Local diagnostic capture failed ({ErrorType}).", error.GetType().Name); }
    }

    private static Dictionary<string, JsonElement> NormalizeEventPayload(
        JsonElement? eventPayload,
        IReadOnlyList<DriverValue> values)
    {
        if (eventPayload is { ValueKind: JsonValueKind.Object } objectPayload)
            return objectPayload.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal);
        var payload = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (eventPayload is { } value) payload["value"] = value.Clone();
        foreach (var item in values) payload[item.PointId] = item.Value.Clone();
        return payload;
    }

    private async ValueTask<bool> VerifyReadbackAsync(
        ManagedDriver managed,
        Guid commandId,
        string? expression,
        JsonElement parameters,
        Dictionary<string, JsonElement> output,
        CancellationToken cancellationToken)
    {
        if (!ReadbackExpression.TryParse(expression, out var parsed)) return false;
        var definition = managed.Profile.Properties
            .FirstOrDefault(point => point.PointId == parsed.PointId);
        if (definition is null) return false;
        var point = new DriverPoint(definition.PointId, definition.Address ?? definition.PointId, definition.DataType.ToString(), definition.Length);
        var stopwatch = Stopwatch.StartNew();
        DriverReadResult? result = null;
        try
        {
            result = await runtime.ReadAsync(managed.InstanceId, new DriverReadRequest([point]), cancellationToken);
            stopwatch.Stop();
            var value = result.Values.FirstOrDefault();
            var normalized = result.Succeeded && value is not null ? NormalizeValue(definition, value.Value) : default(JsonElement?);
            await RecordDiagnosticAsync(
                managed, DeviceDiagnosticOperationKind.Readback, commandId.ToString("N"), [definition.PointId],
                result.RequestFrame, result.ResponseFrame,
                value is null ? null : new Dictionary<string, JsonElement> { [definition.PointId] = value.Value },
                normalized is null ? null : new Dictionary<string, JsonElement> { [definition.PointId] = normalized.Value },
                stopwatch.Elapsed.TotalMilliseconds, result.Succeeded && value is not null,
                result.ErrorCode, result.ErrorMessage, cancellationToken);
            if (!result.Succeeded || value is null || value.Quality != DriverDataQuality.Good) return false;
            output["readbackPoint"] = JsonSerializer.SerializeToElement(definition.PointId);
            output["readbackValue"] = normalized!.Value;
            await PublishValuesAsync(managed, managed.Device.Id, [value], null, null, cancellationToken, source: "DriverReadback", correlationId: commandId.ToString("N"));
            return parsed.Evaluate(normalized.Value, parameters);
        }
        catch (Exception exception)
        {
            stopwatch.Stop();
            if (result is null)
            {
                await RecordDiagnosticAsync(
                    managed, DeviceDiagnosticOperationKind.Readback, commandId.ToString("N"), [definition.PointId],
                    null, null, null, null, stopwatch.Elapsed.TotalMilliseconds,
                    false, "driver.readback_exception", exception.Message, cancellationToken);
            }
            throw;
        }
    }

    private async ValueTask RefreshDiagnosticTargetsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var values = await scope.ServiceProvider.GetRequiredService<IDeviceDiagnosticStore>()
            .ListActiveTargetsAsync(now, cancellationToken);
        var next = values.Select(item => (item.TenantId, item.DeviceId)).ToHashSet();
        _diagnosticTargets = next;
        foreach (var managed in _managed.Values)
        {
            var enabled = next.Contains((managed.Device.TenantId, managed.Device.Id));
            if (managed.DiagnosticsEnabled == enabled) continue;
            runtime.SetDiagnostics(managed.InstanceId, enabled);
            managed.DiagnosticsEnabled = enabled;
        }
    }

    private async ValueTask RecordDiagnosticAsync(
        ManagedDriver managed,
        DeviceDiagnosticOperationKind kind,
        string? correlationId,
        IReadOnlyList<string> pointIds,
        byte[]? requestFrame,
        byte[]? responseFrame,
        object? decodedPayload,
        object? transformedPayload,
        double durationMilliseconds,
        bool succeeded,
        string? errorCode,
        string? errorMessage,
        CancellationToken cancellationToken)
    {
        if (configurationProvider?.Offline == true || !_diagnosticTargets.Contains((managed.Device.TenantId, managed.Device.Id))) return;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DeviceDiagnosticCaptureService>().RecordAsync(
                managed.Device.TenantId, managed.Device.Id, kind, correlationId, pointIds,
                requestFrame, responseFrame, decodedPayload, transformedPayload, durationMilliseconds,
                succeeded, errorCode, errorMessage, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to persist diagnostic trace for device {DeviceId}.", managed.Device.Id);
        }
    }

    private static Dictionary<string, JsonElement> ToValueMap(IReadOnlyList<DriverValue> values) => values
        .GroupBy(value => value.PointId, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Last().Value.Clone(), StringComparer.Ordinal);

    private static Dictionary<string, JsonElement> Normalize(ProductProfile profile, IReadOnlyList<DriverValue> values)
    {
        var definitions = profile.Properties.ToDictionary(point => point.PointId, StringComparer.Ordinal);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var value in values)
            result[value.PointId] = definitions.TryGetValue(value.PointId, out var definition)
                ? NormalizeValue(definition, value.Value)
                : value.Value.Clone();
        return result;
    }

    private static JsonElement NormalizeValue(PointDefinition definition, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            var normalized = number * definition.Scale + definition.Offset;
            if (definition.Precision is { } precision) normalized = Math.Round(normalized, precision);
            return JsonSerializer.SerializeToElement(normalized);
        }
        return value.Clone();
    }

    private ValueTask MarkOnlineAsync(Device device, string sessionId, DateTimeOffset observedAt, CancellationToken cancellationToken) =>
        UpdateConnectionAsync(device, sessionId, observedAt, true, cancellationToken);

    private ValueTask MarkOfflineAsync(Device device, string? sessionId, CancellationToken cancellationToken) =>
        UpdateConnectionAsync(device, sessionId, timeProvider.GetUtcNow(), false, cancellationToken);

    private async ValueTask UpdateConnectionAsync(Device device, string? sessionId, DateTimeOffset observedAt, bool online, CancellationToken cancellationToken)
    {
        if (configurationProvider?.Offline == true) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await using var scope = scopeFactory.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IDeviceConnectionStateStore>();
            var current = await store.FindAsync(device.TenantId, device.Id, timeout.Token)
                ?? DeviceConnectionState.Create(device.TenantId, device.Id, timeProvider.GetUtcNow());
            await store.UpsertAsync(online ? current.MarkOnline(sessionId!, observedAt, timeProvider.GetUtcNow())
                : current.MarkOffline(sessionId, timeProvider.GetUtcNow()), timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { logger.LogWarning("Connection state for {DeviceId} could not be reported ({ErrorType}).", device.Id, error.GetType().Name); }
    }

    private static TelemetryQuality MapQuality(IReadOnlyList<DriverValue> values)
    {
        if (values.Any(value => value.Quality is DriverDataQuality.NotConnected)) return TelemetryQuality.Offline;
        if (values.Any(value => value.Quality is not DriverDataQuality.Good and not DriverDataQuality.Uncertain)) return TelemetryQuality.Bad;
        return values.Any(value => value.Quality == DriverDataQuality.Uncertain) ? TelemetryQuality.Uncertain : TelemetryQuality.Good;
    }

    private static JsonElement ParseObject(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static CommandTransportResult Failed(string code, string message) => new(false, false, false, new Dictionary<string, JsonElement>(), code, message);

    private sealed class ManagedDriver(
        Device device,
        ProductProfile profile,
        DriverManifest manifest,
        IReadOnlyList<DriverPoint> pollPoints)
    {
        private readonly Lock _lock = new();
        private bool _polling;
        public Device Device { get; } = device;
        public ProductProfile Profile { get; } = profile;
        public DriverManifest Manifest { get; } = manifest;
        public Guid InstanceId => Device.Id;
        public long DeviceRevision => Device.Revision;
        public Guid ProfileId => Profile.Id;
        public IReadOnlyList<DriverPoint> PollPoints { get; } = pollPoints;
        public DriverPointSchedule Schedule { get; } = new(profile.Properties);
        public DriverSamplePolicy Samples { get; } = new();
        public string SessionId { get; } = $"driver:{device.Id:N}:{Guid.NewGuid():N}";
        public Task? PushTask { get; set; }
        public Task? ConnectionTask { get; set; }
        public Task? DiscoveryTask { get; set; }
        public bool DiagnosticsEnabled { get; set; }
        public GatewayExecutionLease? ExecutionLease { get; set; }
        public ConcurrentQueue<DiscoveredDevice> RecentDiscoveries { get; } = new();
        public void RecordDiscovery(DiscoveredDevice discovered)
        {
            RecentDiscoveries.Enqueue(discovered);
            while (RecentDiscoveries.Count > 100)
                RecentDiscoveries.TryDequeue(out _);
        }
        public bool TryBeginPoll(DateTimeOffset now)
        {
            lock (_lock)
            {
                if (_polling || !Schedule.HasDue(now)) return false;
                _polling = true;
                return true;
            }
        }
        public void EndPoll(IReadOnlyList<DriverPoint> points, DriverReadResult? result, DateTimeOffset now) { lock (_lock) { Schedule.Complete(points, result?.Values ?? [], result?.Succeeded == true, now); _polling = false; } }
    }

    private sealed record ReadbackExpression(
        string PointId,
        string Operator,
        JsonElement Expected,
        IReadOnlyList<string>? ParameterPath)
    {
        public static bool TryParse(string? expression, out ReadbackExpression value)
        {
            value = null!;
            if (string.IsNullOrWhiteSpace(expression)) return false;
            foreach (var operation in new[] { "==", "!=", ">=", "<=", ">", "<" })
            {
                var index = expression.IndexOf(operation, StringComparison.Ordinal);
                if (index <= 0) continue;
                var point = expression[..index].Trim();
                var literal = expression[(index + operation.Length)..].Trim();
                var parameterPath = ParseParameterPath(literal);
                var isJsonLiteral = TryParseJsonLiteral(literal, out var json);
                var expected = isJsonLiteral ? json : JsonSerializer.SerializeToElement(literal);
                value = new ReadbackExpression(point, operation, expected, parameterPath);
                return point.Length > 0
                    && literal.Length > 0
                    && (parameterPath is not null || isJsonLiteral || !literal.Any(char.IsWhiteSpace));
            }
            return false;
        }

        private static IReadOnlyList<string>? ParseParameterPath(string literal)
        {
            const string prefix = "parameters.";
            if (!literal.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var segments = literal[prefix.Length..].Split('.', StringSplitOptions.TrimEntries);
            return segments.Length > 0 && segments.All(segment => segment.Length > 0 && segment.All(character =>
                char.IsLetterOrDigit(character) || character is '_' or '-'))
                ? segments
                : null;
        }

        private static bool TryParseJsonLiteral(string literal, out JsonElement value)
        {
            try
            {
                value = JsonDocument.Parse(literal).RootElement.Clone();
                return true;
            }
            catch (JsonException)
            {
                value = default;
                return false;
            }
        }

        public bool Evaluate(JsonElement actual, JsonElement parameters)
        {
            var expected = Expected;
            if (ParameterPath is not null)
            {
                expected = parameters;
                foreach (var segment in ParameterPath)
                {
                    if (expected.ValueKind != JsonValueKind.Object
                        || !expected.TryGetProperty(segment, out var next))
                    {
                        return false;
                    }
                    expected = next;
                }
            }

            if (actual.ValueKind == JsonValueKind.Number && expected.ValueKind == JsonValueKind.Number)
            {
                int comparison;
                if (actual.TryGetDecimal(out var actualDecimal) && expected.TryGetDecimal(out var expectedDecimal))
                {
                    comparison = actualDecimal.CompareTo(expectedDecimal);
                }
                else if (actual.TryGetDouble(out var actualDouble) && expected.TryGetDouble(out var expectedDouble))
                {
                    comparison = actualDouble.CompareTo(expectedDouble);
                }
                else
                {
                    return false;
                }
                return Operator switch { "==" => comparison == 0, "!=" => comparison != 0, ">=" => comparison >= 0, "<=" => comparison <= 0, ">" => comparison > 0, "<" => comparison < 0, _ => false };
            }
            var equal = JsonElement.DeepEquals(actual, expected);
            return Operator == "==" ? equal : Operator == "!=" && !equal;
        }
    }
}

internal sealed class DriverRuntimeCommandTransport(DeviceDriverCoordinator coordinator) : ICommandTransport
{
    public ValueTask<CommandTransportResult> DispatchAsync(DeviceCommand command, CancellationToken cancellationToken = default) =>
        coordinator.DispatchAsync(command, cancellationToken);
}

internal sealed class GatewayCommandDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<GatewayCommandDispatcherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CommandDispatcher>().DispatchAvailableAsync(cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError(exception, "Gateway command dispatch iteration failed."); }
        }
    }
}
