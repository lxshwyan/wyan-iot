using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Adapters.Mqtt;

namespace IoTPlatform.DeviceGateway;

public sealed class GatewayCommandDispatchGuard(EdgeConfigurationProvider configuration, IPlatformDocumentStore documents,
    TimeProvider clock, IExecutionLeaseClock? leaseClock = null, IMqttCommandPublisher? mqtt = null) : ICommandDispatchGuard
{
    public ValueTask<IReadOnlySet<Guid>> EligibleDevicesAsync(CancellationToken cancellationToken)
    {
        var devices = (configuration.Current?.Devices ?? []).Where(d => d.ConnectionMode == DeviceConnectionMode.DriverManaged || mqtt is not null)
            .Where(d => RootLease(d) is { } lease && configuration.CanExecute(lease.DeviceId)).Select(d => d.Id).ToHashSet();
        return ValueTask.FromResult<IReadOnlySet<Guid>>(devices);
    }
    public async ValueTask<bool> CanDispatchAsync(DeviceCommand command, CancellationToken cancellationToken)
    {
        var device = configuration.FindDevice(command.TenantId, command.DeviceId);
        if (device is null || RootLease(device) is not { } lease || !configuration.CanExecute(lease.DeviceId)) return false;
        return await new GatewayOwnershipService(documents, clock, leaseClock).ValidateAsync(lease, cancellationToken);
    }
    private GatewayExecutionLease? RootLease(Device device)
    {
        for (var depth = 0; depth <= DeviceService.MaximumTopologyDepth; depth++)
        {
            if (device.ParentDeviceId is not { } parent) return configuration.Lease(device.Id);
            var ancestor = configuration.FindDevice(device.TenantId, parent); if (ancestor is null) return null; device = ancestor;
        }
        return null;
    }
}
