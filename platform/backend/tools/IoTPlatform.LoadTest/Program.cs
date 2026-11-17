using System.Diagnostics;
using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Telemetry;

var deviceCount = args.Length > 0 && int.TryParse(args[0], out var parsedDevices) ? parsedDevices : 100;
var pointCount = args.Length > 1 && int.TryParse(args[1], out var parsedPoints) ? parsedPoints : 20;
if (deviceCount is < 1 or > 100_000 || pointCount is < 1 or > 100)
    throw new ArgumentOutOfRangeException(nameof(args), "devices must be 1..100000 and points must be 1..100");

var time = TimeProvider.System;
var service = new TelemetryIngestionService(
    new InMemoryMessageDeduplicationStore(time),
    new InMemoryLatestDeviceStateStore(),
    new InMemoryDeviceShadowStore(),
    new InMemoryTelemetryTimeSeriesStore(),
    new InMemoryDeviceEventStore(),
    time,
    new NullPlatformRealtimePublisher(),
    new NullTelemetryMessageObserver());
var tenantId = Guid.NewGuid();
var profileId = Guid.NewGuid();
var latencies = new long[deviceCount];
var startedMemory = GC.GetTotalMemory(true);
var started = Stopwatch.GetTimestamp();

await Parallel.ForEachAsync(Enumerable.Range(0, deviceCount), new ParallelOptions
{
    MaxDegreeOfParallelism = Math.Max(4, Environment.ProcessorCount * 4)
}, async (index, cancellationToken) =>
{
    var payload = new Dictionary<string, JsonElement>(pointCount, StringComparer.Ordinal);
    for (var point = 0; point < pointCount; point++) payload[$"point.{point:D2}"] = JsonSerializer.SerializeToElement(index + point / 100d);
    var message = new DeviceMessageEnvelope(
        "1.0", $"load-{index:D8}", tenantId, DeviceId(index), null, profileId, 1,
        DeviceMessageKind.Telemetry, DeviceMessageSource.Simulator, time.GetUtcNow(), time.GetUtcNow(), 1,
        TelemetryQuality.Good, $"load-{index:D8}", payload);
    var operationStarted = Stopwatch.GetTimestamp();
    await service.IngestAsync(message, cancellationToken);
    latencies[index] = Stopwatch.GetElapsedTime(operationStarted).Ticks;
});

var elapsed = Stopwatch.GetElapsedTime(started);
Array.Sort(latencies);
var points = (long)deviceCount * pointCount;
var result = new
{
    generatedAt = DateTimeOffset.UtcNow,
    hardware = new
    {
        os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
        logicalProcessors = Environment.ProcessorCount,
        runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
    },
    workload = new { devices = deviceCount, pointsPerMessage = pointCount, points },
    result = new
    {
        elapsedMilliseconds = Math.Round(elapsed.TotalMilliseconds, 2),
        messagesPerSecond = Math.Round(deviceCount / elapsed.TotalSeconds, 2),
        pointsPerSecond = Math.Round(points / elapsed.TotalSeconds, 2),
        p50Milliseconds = Percentile(latencies, 0.50),
        p95Milliseconds = Percentile(latencies, 0.95),
        p99Milliseconds = Percentile(latencies, 0.99),
        managedMemoryDeltaBytes = GC.GetTotalMemory(true) - startedMemory
    }
};
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));

static Guid DeviceId(int index)
{
    Span<byte> bytes = stackalloc byte[16];
    BitConverter.TryWriteBytes(bytes[12..], index + 1);
    return new Guid(bytes);
}

static double Percentile(long[] values, double percentile)
{
    var index = Math.Clamp((int)Math.Ceiling(values.Length * percentile) - 1, 0, values.Length - 1);
    return Math.Round(TimeSpan.FromTicks(values[index]).TotalMilliseconds, 3);
}
