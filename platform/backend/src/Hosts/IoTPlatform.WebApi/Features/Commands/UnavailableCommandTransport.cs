using System.Text.Json;
using IoTPlatform.Modules.Commands;

namespace IoTPlatform.WebApi;

internal sealed class UnavailableCommandTransport : ICommandTransport
{
    public ValueTask<CommandTransportResult> DispatchAsync(
        DeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new CommandTransportResult(
            Accepted: false,
            DeviceAcknowledged: false,
            StateConfirmed: false,
            Output: new Dictionary<string, JsonElement>(),
            Code: "command.gateway_unavailable",
            Message: "Device commands must be dispatched by an active DeviceGateway."));
    }
}
