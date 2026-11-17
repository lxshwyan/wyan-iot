using System.Text.Json;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Commands;

namespace IoTPlatform.Adapters.Simulator;

public sealed class SimulatorCommandTransport(SimulatorOptions? options = null) : ICommandTransport
{
    private readonly SimulatorDriverFactory _factory = new(options);

    public async ValueTask<CommandTransportResult> DispatchAsync(DeviceCommand command, CancellationToken cancellationToken = default)
    {
        if (TrySimulation(command.Parameters, out var simulation))
        {
            if (simulation == "reject")
                return new CommandTransportResult(false, false, false, EmptyOutput(), "simulator.rejected", "Simulator rejected the command.");
            if (simulation == "timeout")
                throw new TimeoutException("Injected simulator timeout.");
        }

        await using var driver = _factory.Create();
        var context = new DriverStartContext(
            Guid.NewGuid(), command.TenantId, command.DeviceId, command.DeviceId.ToString("N"), command.ProfileId,
            EmptyObject(), EmptyObject(), []);
        await driver.StartAsync(context, NullSink.Instance, cancellationToken);
        var result = await driver.InvokeAsync(new DriverCommandRequest(
            command.CommandType, command.Parameters, command.IdempotencyKey, command.Deadline), cancellationToken);
        await driver.StopAsync(cancellationToken);
        var confirmed = result.Succeeded;
        if (simulation == "readback-mismatch") confirmed = false;
        return new CommandTransportResult(
            result.Succeeded,
            result.Succeeded,
            confirmed,
            result.Output,
            result.ErrorCode,
            result.ErrorMessage);
    }

    private static bool TrySimulation(JsonElement parameters, out string? simulation)
    {
        simulation = null;
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("simulate", out var value) || value.ValueKind != JsonValueKind.String)
            return false;
        simulation = value.GetString();
        return true;
    }

    private static IReadOnlyDictionary<string, JsonElement> EmptyOutput() => new Dictionary<string, JsonElement>();
    private static JsonElement EmptyObject() => JsonDocument.Parse("{}").RootElement.Clone();

    private sealed class NullSink : IDriverDataSink
    {
        public static NullSink Instance { get; } = new();
        public ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
