using System.Collections.Concurrent;
using System.Text.Json;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Tools.ModbusSimulator;

public sealed record ModbusFleetVerificationOptions(
    string Host,
    int Port,
    int DeviceCount = 100,
    byte FirstUnitId = 1,
    int MaxConcurrency = 32);

public sealed record ModbusFleetVerificationResult(
    int Total,
    int Succeeded,
    int Failed,
    TimeSpan Elapsed,
    IReadOnlyList<string> Errors);

public static class ModbusFleetVerifier
{
    private static readonly DriverPoint[] Points =
    [
        new("equipment.running", "coil:0:boolean", "Boolean"),
        new("environment.temperature", "holding:0:int16", "Decimal"),
        new("environment.humidity", "holding:1:uint16", "Decimal"),
        new("power.voltage", "holding:2:uint16", "Decimal"),
        new("power.current", "holding:3:uint16", "Decimal"),
        new("power.active_kw", "holding:4:uint16", "Decimal"),
        new("power.energy_kwh", "holding:5:uint32", "Decimal"),
        new("operation.alarm_code", "holding:7:uint16", "Integer"),
        new("operation.heartbeat", "holding:8:uint16", "Integer"),
        new("control.temperature_setpoint", "holding:10:int16", "Decimal"),
        new("device.unit_id", "holding:20:uint16", "Integer"),
    ];

    public static async Task<ModbusFleetVerificationResult> VerifyAsync(
        ModbusFleetVerificationOptions options,
        CancellationToken cancellationToken = default)
    {
        if (options.DeviceCount is < 1 or > 247
            || options.FirstUnitId is 0 or > 247
            || options.FirstUnitId + options.DeviceCount - 1 > 247)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The verification Unit ID range must stay within 1..247.");
        }

        var errors = new ConcurrentBag<string>();
        var succeeded = 0;
        var started = DateTimeOffset.UtcNow;
        await Parallel.ForEachAsync(
            Enumerable.Range(options.FirstUnitId, options.DeviceCount),
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Clamp(options.MaxConcurrency, 1, 64),
            },
            async (value, token) =>
            {
                var unitId = checked((byte)value);
                try
                {
                    await VerifyDeviceAsync(options.Host, options.Port, unitId, token);
                    Interlocked.Increment(ref succeeded);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    errors.Add($"Unit {unitId}: {exception.Message}");
                }
            });

        var orderedErrors = errors.Order(StringComparer.Ordinal).ToArray();
        return new ModbusFleetVerificationResult(
            options.DeviceCount,
            succeeded,
            orderedErrors.Length,
            DateTimeOffset.UtcNow - started,
            orderedErrors);
    }

    private static async Task VerifyDeviceAsync(
        string host,
        int port,
        byte unitId,
        CancellationToken cancellationToken)
    {
        await using var driver = new ModbusTcpDriverFactory().Create();
        var sink = new VerificationSink();
        await driver.StartAsync(
            new DriverStartContext(
                Guid.NewGuid(),
                Guid.Empty,
                Guid.NewGuid(),
                $"modbus-env-{unitId:D3}",
                Guid.Empty,
                JsonSerializer.SerializeToElement(new
                {
                    host,
                    port,
                    connectTimeoutMs = 5_000,
                    requestTimeoutMs = 3_000,
                }),
                JsonSerializer.SerializeToElement(new
                {
                    unitId,
                    functionMappings = new Dictionary<string, object>
                    {
                        ["equipment.run.set"] = new { pointId = "equipment.running", valueParameter = "value" },
                        ["control.temperature_setpoint.set"] = new { pointId = "control.temperature_setpoint", valueParameter = "value" },
                    },
                }),
                Points),
            sink,
            cancellationToken);

        var read = await driver.ReadAsync(new DriverReadRequest(Points), cancellationToken);
        Ensure(read.Succeeded, read.ErrorMessage ?? read.ErrorCode ?? "initial read failed");
        Ensure(read.Values.Count == Points.Length, $"expected {Points.Length} points but received {read.Values.Count}");
        var reportedUnit = read.Values.Single(item => item.PointId == "device.unit_id").Value.GetInt32();
        Ensure(reportedUnit == unitId, $"reported Unit ID {reportedUnit} does not match {unitId}");

        var stop = await driver.InvokeAsync(
            new DriverCommandRequest(
                "equipment.run.set",
                JsonSerializer.SerializeToElement(new { value = false }),
                $"verify-stop-{unitId}",
                DateTimeOffset.UtcNow.AddSeconds(5)),
            cancellationToken);
        Ensure(stop.Succeeded, stop.ErrorMessage ?? stop.ErrorCode ?? "stop command failed");
        var stopped = await driver.ReadAsync(
            new DriverReadRequest([Points.Single(point => point.PointId == "equipment.running")]),
            cancellationToken);
        Ensure(stopped.Succeeded && !stopped.Values.Single().Value.GetBoolean(), "running state did not read back as false");

        var start = await driver.InvokeAsync(
            new DriverCommandRequest(
                "equipment.run.set",
                JsonSerializer.SerializeToElement(new { value = true }),
                $"verify-start-{unitId}",
                DateTimeOffset.UtcNow.AddSeconds(5)),
            cancellationToken);
        Ensure(start.Succeeded, start.ErrorMessage ?? start.ErrorCode ?? "start command failed");
        var running = await driver.ReadAsync(
            new DriverReadRequest([Points.Single(point => point.PointId == "equipment.running")]),
            cancellationToken);
        Ensure(running.Succeeded && running.Values.Single().Value.GetBoolean(), "running state did not read back as true");

        var setpoint = 20 + unitId % 10;
        var set = await driver.InvokeAsync(
            new DriverCommandRequest(
                "control.temperature_setpoint.set",
                JsonSerializer.SerializeToElement(new { value = setpoint }),
                $"verify-setpoint-{unitId}",
                DateTimeOffset.UtcNow.AddSeconds(5)),
            cancellationToken);
        Ensure(set.Succeeded, set.ErrorMessage ?? set.ErrorCode ?? "setpoint command failed");
        var setpointRead = await driver.ReadAsync(
            new DriverReadRequest([Points.Single(point => point.PointId == "control.temperature_setpoint")]),
            cancellationToken);
        Ensure(setpointRead.Succeeded && setpointRead.Values.Single().Value.GetInt32() == setpoint, "setpoint readback does not match");
        Ensure(sink.Statuses.Contains(DriverConnectionStatus.Online), "driver did not report online");
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class VerificationSink : IDriverDataSink
    {
        public ConcurrentBag<DriverConnectionStatus> Statuses { get; } = [];
        public ValueTask OnDataAsync(DriverPushMessage message, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnDiscoveredAsync(DiscoveredDevice device, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask OnConnectionChangedAsync(DriverConnectionChange change, CancellationToken cancellationToken)
        {
            Statuses.Add(change.Status);
            return ValueTask.CompletedTask;
        }
    }
}
