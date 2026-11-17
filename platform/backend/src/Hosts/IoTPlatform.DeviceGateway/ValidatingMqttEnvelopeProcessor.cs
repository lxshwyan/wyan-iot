using IoTPlatform.Adapters.Mqtt;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

public sealed class ValidatingMqttEnvelopeProcessor(
    IServiceScopeFactory scopeFactory,
    BoundedIngestionPipeline pipeline,
    MqttCommandResultHandler? commandResults = null, EdgeConfigurationProvider? configurationProvider = null) : IMqttEnvelopeProcessor
{
    public async ValueTask ProcessAsync(
        DeviceMessageEnvelope envelope,
        MqttDeviceIdentity identity,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await ProcessCoreAsync(envelope, identity, null, cancellationToken);
        }
        catch (DeviceAuthenticationException exception)
        {
            throw new MqttMessageRejectedException(exception.ErrorCode, exception.Message);
        }
        catch (ResourceNotFoundException exception)
        {
            throw new MqttMessageRejectedException(exception.ErrorCode, exception.Message);
        }
        catch (DomainRuleException exception)
        {
            throw new MqttMessageRejectedException(exception.ErrorCode, exception.Message);
        }
    }

    public async ValueTask ProcessAsync(DeviceMessageEnvelope envelope, MqttDeviceIdentity identity,
        IMqttIngressTrace? trace, CancellationToken cancellationToken = default)
    {
        try { await ProcessCoreAsync(envelope, identity, trace, cancellationToken); }
        catch (DeviceAuthenticationException exception) { throw new MqttMessageRejectedException(exception.ErrorCode, exception.Message); }
        catch (ResourceNotFoundException exception) { throw new MqttMessageRejectedException(exception.ErrorCode, exception.Message); }
        catch (DomainRuleException exception) { throw new MqttMessageRejectedException(exception.ErrorCode, exception.Message); }
    }

    private async ValueTask ProcessCoreAsync(
        DeviceMessageEnvelope envelope,
        MqttDeviceIdentity identity,
        IMqttIngressTrace? trace,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var devices = scope.ServiceProvider.GetRequiredService<DeviceService>();
        var products = scope.ServiceProvider.GetRequiredService<ProductProfileService>();
        var publisherId = envelope.GatewayId ?? envelope.DeviceId;
        var publisher = await devices.AuthenticateAsync(
            envelope.TenantId,
            publisherId,
            identity.KeyId,
            identity.Secret,
            cancellationToken);
        if (publisher.ConnectionMode != DeviceConnectionMode.PlatformAuthenticated)
        {
            throw new DomainRuleException(
                "mqtt.publisher_mode_invalid",
                "MQTT publisher must use PlatformAuthenticated connection mode.");
        }

        var target = publisherId == envelope.DeviceId
            ? publisher
            : await devices.GetRequiredAsync(envelope.TenantId, envelope.DeviceId, cancellationToken);
        if (target.LifecycleStatus != DeviceLifecycleStatus.Active)
            throw new DeviceAuthenticationException("目标设备未启用。");
        if (envelope.GatewayId is { } gatewayId)
            await EnsureDescendantAsync(target, gatewayId, devices, cancellationToken);
        else if (target.ParentDeviceId is not null)
            throw new DomainRuleException(
                "mqtt.gateway_identity_required",
                "子设备消息必须声明并使用其上级网关凭证认证。");

        trace?.Identify(envelope, true);
        trace?.Complete();
        if (configurationProvider?.OwnershipEnforced == true)
        {
            trace?.Start("Route");
            var root = target;
            for (var depth = 0; root.ParentDeviceId is { } parent && depth < DeviceService.MaximumTopologyDepth; depth++)
                root = await devices.GetRequiredAsync(root.TenantId, parent, cancellationToken);
            if (!configurationProvider.CanExecute(root.Id) || configurationProvider.FindDevice(target.TenantId, target.Id) is null)
                throw new MqttMessageIgnoredException("设备未分配给当前网关，消息由所属网关处理。");
            trace?.Complete();
        }
        trace?.Start("Model");
        if (target.ProductProfileId != envelope.ProfileId)
            throw new DomainRuleException(
                "telemetry.profile_binding_mismatch",
                "消息 Profile 与设备当前绑定不一致。");
        var profile = await products.GetRequiredAsync(
            envelope.TenantId,
            envelope.ProfileId,
            cancellationToken);
        if (profile.Version != envelope.ProfileVersion
            || profile.Status is ProfileStatus.Draft or ProfileStatus.Validating)
        {
            throw new DomainRuleException(
                "telemetry.profile_version_mismatch",
                "消息 Profile 版本无效或尚未发布。");
        }

        if (envelope.Kind == DeviceMessageKind.CommandResult)
        {
            if (commandResults is null)
                throw new DomainRuleException("command.result_handler_unavailable", "MQTT command result handling is not available.");
            trace?.Complete();
            trace?.Start("Acknowledge");
            await commandResults.HandleAsync(envelope, cancellationToken);
            trace?.Complete();
        }
        else
        {
            ProfilePayloadValidator.ValidateMessage(profile, envelope.Kind, envelope.EventType, envelope.Payload);
            trace?.Complete();
            trace?.Start("Time");
            scope.ServiceProvider.GetRequiredService<TelemetryIngestionService>().ValidateEnvelope(envelope);
            trace?.Complete(output: new
            {
                envelope.ObservedAt,
                envelope.ReceivedAt,
                clockSkewSeconds = (envelope.ObservedAt - envelope.ReceivedAt).TotalSeconds
            });
            trace?.Start("Persist");
            var receipt = await pipeline.SubmitWithReceiptAsync(envelope, cancellationToken);
            trace?.Complete(output: receipt, outcome: receipt?.Duplicate == true ? "Duplicate" : receipt?.Late == true ? "Late" : "Succeeded");
        }
        var sessionId = $"mqtt:{publisherId:N}:{identity.KeyId}";
        await devices.RecordOnlineAsync(
            envelope.TenantId,
            target.Id,
            sessionId,
            envelope.ObservedAt,
            cancellationToken);
        if (publisher.Id != target.Id)
        {
            await devices.RecordOnlineAsync(
                envelope.TenantId,
                publisher.Id,
                sessionId,
                envelope.ObservedAt,
                cancellationToken);
        }
    }

    private static async ValueTask EnsureDescendantAsync(
        Device target,
        Guid gatewayId,
        DeviceService devices,
        CancellationToken cancellationToken)
    {
        var current = target;
        for (var depth = 1; depth <= DeviceService.MaximumTopologyDepth; depth++)
        {
            if (current.ParentDeviceId is not { } parentId)
                break;
            if (parentId == gatewayId)
                return;
            current = await devices.GetRequiredAsync(target.TenantId, parentId, cancellationToken);
        }

        throw new DomainRuleException(
            "mqtt.gateway_topology_mismatch",
            "MQTT gateway is not an ancestor of the target device.");
    }
}

public sealed class LoggingMqttIngressObserver(
    Microsoft.Extensions.Logging.ILogger<LoggingMqttIngressObserver> logger,
    IServiceScopeFactory? scopeFactory = null) : IMqttIngressObserver
{
    public async ValueTask<IMqttIngressTrace?> BeginAsync(string topic, MqttDeviceIdentity? identity,
        DateTimeOffset receivedAt, CancellationToken cancellationToken = default)
    {
        if (scopeFactory is null) return null;
        var scope = scopeFactory.CreateAsyncScope();
        var diagnostics = scope.ServiceProvider.GetService<DataPipelineDiagnostics>();
        if (diagnostics is null) { await scope.DisposeAsync(); return null; }
        var capture = diagnostics.Begin("MQTT");
        var parts = topic.Split('/');
        if (parts.Length == 5 && Guid.TryParse(parts[2], out var tenant) && Guid.TryParse(parts[3], out var device))
        {
            capture.Identify(tenant, device, false);
            if (identity is not null)
            {
                try
                {
                    await scope.ServiceProvider.GetRequiredService<DeviceService>().AuthenticateAsync(
                        tenant, device, identity.KeyId, identity.Secret, cancellationToken);
                    capture.Identify(tenant, device, true);
                }
                catch (DeviceAuthenticationException) { }
                catch (Exception exception) when (exception is not OperationCanceledException)
                { logger.LogWarning("Could not verify MQTT diagnostic identity: {Type}", exception.GetType().Name); }
            }
        }
        capture.Complete(output: new { topic, receivedAt });
        return new MqttTrace(scope, capture, logger);
    }

    private sealed class MqttTrace(AsyncServiceScope scope, DataPipelineCapture capture,
        Microsoft.Extensions.Logging.ILogger logger) : IMqttIngressTrace
    {
        private string? _state;
        private string _stage = "Receive";
        public void Identify(DeviceMessageEnvelope envelope, bool verified) => capture.Identify(envelope.TenantId,
            envelope.DeviceId, verified, envelope.MessageId, envelope.CorrelationId, envelope.ObservedAt, envelope.Payload.Count);
        public void Start(string stage) { _stage = stage; capture.Start(stage); }
        public void Complete(object? input = null, object? output = null, string outcome = "Succeeded")
        {
            capture.Complete(outcome, input, output);
            if (_stage == "Persist") _state = outcome == "Duplicate" ? "Duplicate" : outcome == "Late" ? "StoredLate" : "Stored";
            else if (_stage == "Acknowledge") _state = "Acknowledged";
        }
        public void Fail(string code, string message) => capture.Fail(code, message);
        public async ValueTask FinishAsync(string state, CancellationToken cancellationToken = default)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await capture.SaveAsync(state == "Stored" ? _state ?? state : state, timeout.Token); }
            catch (Exception exception) { logger.LogWarning(exception, "Could not save MQTT diagnostic {TraceId}.", capture.Id); }
        }
        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }

    public ValueTask OnRejectedAsync(
        string topic,
        string? messageId,
        string code,
        string reason,
        CancellationToken cancellationToken = default)
    {
        logger.LogWarning(
            "Rejected MQTT message {MessageId} on topic {Topic} with code {Code}: {Reason}",
            messageId ?? "unknown",
            topic,
            code,
            reason);
        return ValueTask.CompletedTask;
    }
}
