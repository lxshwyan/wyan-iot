using System.Net;
using System.Text.Json;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Products;
using IoTPlatform.Tools.ModbusSimulator;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class ModbusFleetSimulatorTests
{
    [Fact]
    public async Task One_endpoint_exposes_100_isolated_devices_with_real_read_write_and_readback()
    {
        await using var server = new ModbusFleetServer(new ModbusFleetServerOptions(
            IPAddress.Loopback,
            Port: 0,
            DeviceCount: 100,
            FirstUnitId: 1,
            UpdateInterval: TimeSpan.FromMilliseconds(100)));
        await server.StartAsync();

        var result = await ModbusFleetVerifier.VerifyAsync(new ModbusFleetVerificationOptions(
            "127.0.0.1",
            server.Port,
            DeviceCount: 100,
            FirstUnitId: 1,
            MaxConcurrency: 32));

        Assert.Equal(100, result.Total);
        Assert.True(result.Succeeded == 100, string.Join(Environment.NewLine, result.Errors.Take(10)));
        Assert.Equal(0, result.Failed);
        Assert.Empty(result.Errors);
        Assert.Equal(100, server.Devices.Count);
        Assert.All(server.Devices, device => Assert.True(
            device.TryReadBits(false, ModbusFleetDevice.RunningCoilAddress, 1, out var values)
            && Assert.Single(values)));
    }

    [Fact]
    public void Environment_controller_template_matches_simulator_register_contract()
    {
        var template = ProductProfileTemplates.GetRequired("modbus-tcp-environment-controller");

        Assert.Equal("core.modbus-tcp", template.DriverId);
        Assert.Contains(template.Properties, point => point.PointId == "device.unit_id" && point.Address == "holding:20:uint16");
        Assert.Contains(template.Properties, point => point.PointId == "environment.temperature" && point.Address == "holding:0:int16");
        Assert.Contains(template.Properties, point => point.PointId == "equipment.running" && point.Address == "coil:0:boolean");
        Assert.Contains(template.Properties, point => point.PointId == "control.temperature_setpoint" && point.Address == "holding:10:int16");
        Assert.Contains(template.Functions, item => item.FunctionId == "equipment.run.set");
        Assert.Contains(template.Functions, item => item.FunctionId == "control.temperature_setpoint.set");
    }

    [Fact]
    public async Task Driver_batches_contiguous_points_for_small_server_polling()
    {
        await using var server = new ModbusFleetServer(new ModbusFleetServerOptions(
            IPAddress.Loopback,
            Port: 0,
            DeviceCount: 1,
            FirstUnitId: 1));
        await server.StartAsync();

        var template = ProductProfileTemplates.GetRequired("modbus-tcp-environment-controller");
        var points = template.Properties
            .Select(point => new DriverPoint(
                point.PointId,
                point.Address ?? throw new InvalidOperationException($"Template point '{point.PointId}' has no address."),
                point.DataType.ToString(),
                point.Length))
            .ToArray();
        await using var driver = new ModbusTcpDriverFactory().Create();
        await driver.StartAsync(
            new DriverStartContext(
                Guid.NewGuid(),
                Guid.Empty,
                Guid.NewGuid(),
                "modbus-env-001",
                Guid.Empty,
                JsonSerializer.SerializeToElement(new { host = "127.0.0.1", port = server.Port }),
                JsonSerializer.SerializeToElement(new { unitId = 1 }),
                points),
            new NullDriverSink(),
            CancellationToken.None);

        var before = server.RequestCount;
        var result = await driver.ReadAsync(new DriverReadRequest(points), CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorMessage ?? result.ErrorCode);
        Assert.Equal(points.Length, result.Values.Count);
        Assert.Equal(5, server.RequestCount - before);
    }

    private sealed class NullDriverSink : IDriverDataSink
    {
        public ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
