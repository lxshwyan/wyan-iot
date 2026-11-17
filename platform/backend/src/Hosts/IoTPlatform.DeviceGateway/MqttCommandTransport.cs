using System.Text.Json;
using IoTPlatform.Adapters.Mqtt;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Diagnostics;
using Microsoft.Extensions.Logging;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using Microsoft.Extensions.DependencyInjection;

namespace IoTPlatform.DeviceGateway;

internal sealed class RoutedCommandTransport(
    DeviceDriverCoordinator coordinator,
    IServiceScopeFactory scopeFactory,
    IMqttCommandPublisher? mqttPublisher) : ICommandTransport
{
    public async ValueTask<CommandTransportResult> DispatchAsync(
        DeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var devices = scope.ServiceProvider.GetRequiredService<DeviceService>();
        var target = await devices.GetRequiredAsync(command.TenantId, command.DeviceId, cancellationToken);
        if (target.ConnectionMode == DeviceConnectionMode.DriverManaged)
            return await coordinator.DispatchAsync(command, cancellationToken);
        var capture = scope.ServiceProvider.GetService<DataPipelineDiagnostics>()?.Begin("MQTTCommand", "Downlink", "mqtt.normalized",
            DocumentData.StableId($"command-pipeline:{command.TenantId}:{command.Id}"));
        capture?.Identify(command.TenantId, command.DeviceId, true, command.Id.ToString("N"), command.CorrelationId);
        var state = "Failed";
        try
        {
            if (mqttPublisher is null)
                throw new InvalidOperationException("MQTT command transport is disabled for this gateway.");

            capture?.Start("Route");
            var publisher = target;
            for (var depth = 0; publisher.ParentDeviceId is { } parentId; depth++)
            {
                if (depth >= DeviceService.MaximumTopologyDepth)
                    throw new DomainRuleException("device.topology_depth_exceeded", "设备拓扑层级超过平台限制。");
                publisher = await devices.GetRequiredAsync(command.TenantId, parentId, cancellationToken);
            }

            capture?.Complete(output: new { publisherDeviceId = publisher.Id });
            capture?.Start("Encode");
            var topic = $"iot/v1/{command.TenantId:D}/{publisher.Id:D}/commands/{command.Id:D}";
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = "1.0",
                commandId = command.Id,
                command.TenantId,
                deviceId = command.DeviceId,
                gatewayId = publisher.Id == command.DeviceId ? (Guid?)null : publisher.Id,
                profileId = command.ProfileId,
                command.CommandType,
                command.Parameters,
                successCriterion = command.SuccessCriterion.ToString(),
                command.Deadline,
                correlationId = command.Id.ToString("D"),
                replyTopic = $"iot/v1/{command.TenantId:D}/{publisher.Id:D}/messages",
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            capture?.Complete(input: command.Parameters, output: new { topic, payloadBytes = payload.Length, command.CommandType });
            capture?.Start("Publish");
            await mqttPublisher.PublishAsync(topic, payload, cancellationToken);
            capture?.Complete(output: new { qos = 1, topic });
            state = "AwaitingDeviceReply";
            return new CommandTransportResult(
                Accepted: true,
                DeviceAcknowledged: false,
                StateConfirmed: false,
                Output: new Dictionary<string, JsonElement>
                {
                    ["topic"] = JsonSerializer.SerializeToElement(topic),
                    ["publisherDeviceId"] = JsonSerializer.SerializeToElement(publisher.Id),
                },
                Code: "mqtt.command_published",
                Message: "Command was published with QoS 1 and is awaiting the device result.",
                PendingDeviceReply: true);
        }
        catch (Exception error) { capture?.Fail(error); throw; }
        finally
        {
            if (capture is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try { await capture.SaveAsync(state, timeout.Token); }
                catch (Exception error) { scope.ServiceProvider.GetService<ILogger<RoutedCommandTransport>>()?.LogWarning("Command trace was not saved ({ErrorType}).", error.GetType().Name); }
            }
        }

    }
}

public sealed class MqttCommandResultHandler(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider)
{
    public async ValueTask HandleAsync(
        DeviceMessageEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        var commandId = ReadCommandId(envelope);
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ICommandStore>();
        var committer = scope.ServiceProvider.GetRequiredService<ICommandStateCommitter>();
        var command = await store.FindAsync(envelope.TenantId, commandId, cancellationToken)
            ?? throw new DomainRuleException("command.not_found", "Command result does not match an existing command.");
        if (command.DeviceId != envelope.DeviceId || command.ProfileId != envelope.ProfileId)
            throw new DomainRuleException("command.result_identity_mismatch", "Command result device or profile does not match the command.");
        if (command.IsTerminal) return;

        var result = ParseResult(envelope.Payload);
        var updated = command.ApplyDeviceReply(result, timeProvider.GetUtcNow());
        if (await committer.TryCommitAsync(updated, command.Revision, cancellationToken))
        { await RecordReplyAsync(scope.ServiceProvider, envelope, updated); return; }

        var current = await store.FindAsync(envelope.TenantId, commandId, cancellationToken)
            ?? throw new DomainRuleException("command.not_found", "Command disappeared while applying its result.");
        if (current.IsTerminal) return;
        updated = current.ApplyDeviceReply(result, timeProvider.GetUtcNow());
        if (!await committer.TryCommitAsync(updated, current.Revision, cancellationToken))
            throw new DomainRuleException("command.revision_conflict", "Command result was modified concurrently.");
        await RecordReplyAsync(scope.ServiceProvider, envelope, updated);
    }

    private static async ValueTask RecordReplyAsync(IServiceProvider services, DeviceMessageEnvelope envelope, DeviceCommand command)
    {
        if (services.GetService<DataPipelineDiagnostics>() is not { } diagnostics) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            var id = DocumentData.StableId($"command-pipeline:{command.TenantId}:{command.Id}");
            var prior = await diagnostics.FindAsync(command.TenantId, id, timeout.Token);
            var capture = prior is null ? diagnostics.Begin("MQTTCommand", "Downlink", "mqtt.normalized", id)
                : await diagnostics.ResumeAsync(prior, timeout.Token);
            capture.Identify(command.TenantId, command.DeviceId, true, command.Id.ToString("N"), envelope.CorrelationId, envelope.ObservedAt);
            capture.Start("Acknowledge");
            capture.Complete(command.Status == DeviceCommandStatus.Succeeded ? "Succeeded" : command.IsTerminal ? "Failed" : "Pending",
                input: envelope.Payload, output: new { command.Status }, code: command.Status == DeviceCommandStatus.Succeeded ? null : "command.device_reply");
            await capture.SaveAsync(command.Status == DeviceCommandStatus.Succeeded ? "CommandSucceeded" : command.IsTerminal ? "Failed" : "AwaitingDeviceReply", timeout.Token);
        }
        catch (Exception error) { services.GetService<ILogger<MqttCommandResultHandler>>()?.LogWarning("Command reply trace was not saved ({ErrorType}).", error.GetType().Name); }
    }

    private static Guid ReadCommandId(DeviceMessageEnvelope envelope)
    {
        if (envelope.Payload.TryGetValue("commandId", out var value)
            && value.ValueKind == JsonValueKind.String
            && Guid.TryParse(value.GetString(), out var payloadId))
            return payloadId;
        if (Guid.TryParse(envelope.CorrelationId, out var correlationId)) return correlationId;
        throw new DomainRuleException("command.result_id_required", "Command result requires a valid commandId or correlationId.");
    }

    private static CommandTransportResult ParseResult(IReadOnlyDictionary<string, JsonElement> payload)
    {
        var accepted = ReadBoolean(payload, "accepted", required: true);
        var acknowledged = ReadBoolean(payload, "deviceAcknowledged", required: true);
        var stateConfirmed = ReadBoolean(payload, "stateConfirmed", required: false);
        var output = payload.TryGetValue("output", out var outputValue) && outputValue.ValueKind == JsonValueKind.Object
            ? outputValue.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>();
        return new CommandTransportResult(
            accepted,
            acknowledged,
            stateConfirmed,
            output,
            ReadString(payload, "code"),
            ReadString(payload, "message"));
    }

    private static bool ReadBoolean(
        IReadOnlyDictionary<string, JsonElement> payload,
        string name,
        bool required)
    {
        if (!payload.TryGetValue(name, out var value))
        {
            if (!required) return false;
            throw new DomainRuleException("command.result_invalid", $"Command result field '{name}' is required.");
        }
        if (value.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
            throw new DomainRuleException("command.result_invalid", $"Command result field '{name}' must be boolean.");
        return value.GetBoolean();
    }

    private static string? ReadString(IReadOnlyDictionary<string, JsonElement> payload, string name)
    {
        if (!payload.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new DomainRuleException("command.result_invalid", $"Command result field '{name}' must be a string.");
        return value.GetString();
    }
}
