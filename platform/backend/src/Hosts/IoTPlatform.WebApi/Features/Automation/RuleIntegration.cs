using System.Security.Cryptography;
using System.Text;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class RuleTelemetryObserver(RuleEngine engine) : ITelemetryMessageObserver
{
    public ValueTask OnAcceptedAsync(DeviceMessageEnvelope message, IngestionReceipt receipt, CancellationToken cancellationToken = default) =>
        message.Backfill ? ValueTask.CompletedTask : engine.EvaluateAsync(message, cancellationToken: cancellationToken);
}

internal sealed class RuleCommandSink(
    DeviceService devices,
    ProductProfileService profiles,
    CommandService commands,
    IAuditStore auditStore,
    TimeProvider timeProvider) : IRuleCommandSink
{
    public async ValueTask<Guid?> SubmitAsync(RuleCommandRequest request, CancellationToken cancellationToken = default)
    {
        var device = await devices.GetRequiredAsync(request.TenantId, request.DeviceId, cancellationToken);
        if (device.LifecycleStatus != DeviceLifecycleStatus.Active) return null;
        var profile = await profiles.GetRequiredAsync(request.TenantId, device.ProductProfileId, cancellationToken);
        var definition = profile.Functions.FirstOrDefault(function => function.FunctionId == request.CommandType);
        if (definition is null) return null;
        var keyMaterial = $"{request.RuleId:N}:{request.DeviceId:N}:{request.CorrelationId}:{request.LinkageDepth}";
        var key = "rule-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial))).ToLowerInvariant();
        var result = await commands.SubmitAsync(new SubmitCommand(
            request.TenantId, request.DeviceId, profile.Id, definition, request.Parameters,
            key, request.CorrelationId, null), cancellationToken);
        if (result.Created)
        {
            await auditStore.AppendAsync(AuditEvent.Create(
                Guid.NewGuid(), request.TenantId, $"rule:{request.RuleId:N}", PlatformActions.CommandsExecute,
                "command", result.Command.Id, AuditOutcome.Succeeded, request.CorrelationId, null,
                $"rule linkage depth {request.LinkageDepth}", timeProvider.GetUtcNow()), cancellationToken);
        }
        return result.Command.Id;
    }
}
