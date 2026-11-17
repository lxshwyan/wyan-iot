using System.Diagnostics;
using System.Runtime.InteropServices;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Mqtt;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.Adapters.ModbusRtu;
using IoTPlatform.Adapters.OpcUa;
using IoTPlatform.Adapters.Bacnet;
using IoTPlatform.Adapters.S7;
using IoTPlatform.Adapters.Snmp;
using IoTPlatform.Adapters.Redfish;
using IoTPlatform.Adapters.NewLifeIoT;
using IoTPlatform.Adapters.PostgreSql;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.DeviceGateway;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new DataPipelineOptions());
builder.Services.AddSingleton<DataPipelineSampling>();
builder.Services.AddScoped<DataPipelineDiagnostics>();
builder.Services.AddScoped<DiscoveryCatalog>();
builder.Services.AddSingleton<ManagedDriverRegistry>();
if (builder.Configuration.GetValue("Drivers:AllowRemoteUpdates", false) && builder.Configuration["Persistence:Provider"] != "PostgreSql")
    throw new InvalidOperationException("Managed driver updates require shared PostgreSQL persistence.");
builder.Services.AddSingleton<IIdGenerator, SystemIdGenerator>();
builder.Services.AddSingleton<IPlatformRealtimePublisher, NullPlatformRealtimePublisher>();
builder.Services.AddSingleton(new BoundedIngestionPipeline(
    builder.Configuration.GetValue("Ingestion:Capacity", 10_000),
    builder.Configuration.GetValue("Ingestion:BatchSize", 500)));

var persistenceProvider = builder.Configuration["Persistence:Provider"] ?? "InMemory";
if (persistenceProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<IPlatformDocumentStore, InMemoryPlatformDocumentStore>();
    builder.Services.AddSingleton<IProductProfileStore, InMemoryProductProfileStore>();
    builder.Services.AddSingleton<IDeviceStore, InMemoryDeviceStore>();
    builder.Services.AddSingleton<IDeviceCredentialStore, InMemoryDeviceCredentialStore>();
    builder.Services.AddSingleton<IDeviceConnectionStateStore, InMemoryDeviceConnectionStateStore>();
    builder.Services.AddSingleton<ITenantAccessStore, InMemoryTenantAccessStore>();
    builder.Services.AddSingleton<IAuditStore, InMemoryAuditStore>();
    builder.Services.AddSingleton<ITelemetryMessageObserver, NullTelemetryMessageObserver>();
    builder.Services.AddSingleton<IMessageDeduplicationStore, InMemoryMessageDeduplicationStore>();
    builder.Services.AddSingleton<ILatestDeviceStateStore, InMemoryLatestDeviceStateStore>();
    builder.Services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>();
    builder.Services.AddSingleton<ITelemetryTimeSeriesStore, InMemoryTelemetryTimeSeriesStore>();
    builder.Services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
    builder.Services.AddSingleton<ICommandStore, InMemoryCommandStore>();
    builder.Services.AddSingleton<IBatchCommandStore, InMemoryBatchCommandStore>();
    builder.Services.AddSingleton<ICommandResultObserver, NullCommandResultObserver>();
    builder.Services.AddSingleton<ICommandStateCommitter, ObservingCommandStateCommitter>();
    builder.Services.AddSingleton<IGatewayRuntimeStore, InMemoryGatewayRuntimeStore>();
    builder.Services.AddSingleton<IDeviceDiagnosticStore, InMemoryDeviceDiagnosticStore>();
    builder.Services.AddSingleton<IDeviceCommissioningStore, InMemoryDeviceCommissioningStore>();
}
else if (persistenceProvider.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddPostgreSqlPersistence(builder.Configuration);
    builder.Services.AddScoped<ITelemetryMessageObserver, TelemetryOutboxObserver>();
    builder.Services.AddScoped<ICommandResultObserver, CommandOutboxObserver>();
}
else
{
    throw new InvalidOperationException($"Unsupported Persistence:Provider={persistenceProvider}.");
}

builder.Services.AddSingleton<EdgeConfigurationProvider>();
if (builder.Configuration.GetValue("Edge:Enabled", persistenceProvider.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)))
{
    var directory = Path.GetFullPath(builder.Configuration["Edge:StateDirectory"] ?? "/app/edge");
    if (directory == Path.GetPathRoot(directory)) throw new InvalidOperationException("Edge state requires a private directory, not a filesystem root.");
    if (new DirectoryInfo(directory).LinkTarget is not null) throw new InvalidOperationException("Edge state directory cannot be a link.");
    Directory.CreateDirectory(directory);
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var keys = Path.Combine(directory, "keys"); Directory.CreateDirectory(keys);
    if (new DirectoryInfo(keys).LinkTarget is not null) throw new InvalidOperationException("Edge key directory cannot be a link.");
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keys, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    builder.Services.AddDataProtection().SetApplicationName("IoTPlatform.Edge")
        .PersistKeysToFileSystem(new DirectoryInfo(keys));
    builder.Services.AddSingleton(new EdgeStorageOptions(directory,
        builder.Configuration.GetValue("Edge:MaximumMessages", 50_000),
        builder.Configuration.GetValue("Edge:MaximumPayloadBytes", 268_435_456L),
        builder.Configuration.GetValue("Edge:RetentionHours", 72),
        builder.Configuration.GetValue("Edge:ConfigurationAgeHours", 72)));
    builder.Services.AddSingleton<EdgeDataStore>();
    builder.Services.AddHostedService<EdgeDeliveryWorker>();
    builder.Services.AddHostedService<EdgeBufferActionWorker>();
}

builder.Services.AddScoped<TelemetryIngestionService>();
builder.Services.AddScoped<ProductProfileService>();
builder.Services.AddScoped<DeviceService>();
builder.Services.AddScoped<DeviceDiagnosticCaptureService>();
builder.Services.AddScoped<CommandService>();
builder.Services.AddSingleton(services =>
{
    var runtime = new DriverRuntimeManager();
    runtime.Register(new ModbusTcpDriverFactory());
    runtime.Register(new NewLifeModbusTcpDriverFactory());
    runtime.Register(new ModbusRtuDriverFactory());
    runtime.Register(new OpcUaDriverFactory());
    runtime.Register(new BacnetDriverFactory());
    runtime.Register(new S7DriverFactory());
    runtime.Register(new SnmpDriverFactory());
    runtime.Register(new RedfishDriverFactory());
    var enableSimulator = builder.Configuration.GetValue<bool?>("Drivers:EnableSimulator")
        ?? builder.Environment.IsDevelopment();
    if (enableSimulator)
    {
        if (builder.Environment.IsProduction())
            throw new InvalidOperationException("Production DeviceGateway cannot enable the Simulator driver.");
        runtime.Register(new SimulatorDriverFactory());
    }
    var directory = builder.Configuration["Drivers:PluginDirectory"];
    if (!string.IsNullOrWhiteSpace(directory))
        DriverPluginLoader.LoadDirectory(runtime, directory, builder.Configuration.GetValue("Drivers:RequireChecksums", true));
    services.GetRequiredService<ManagedDriverRegistry>().Load(runtime);
    return runtime;
});
builder.Services.AddSingleton<DeviceDriverCoordinator>();
builder.Services.AddScoped<CommandDispatcher>();
if (builder.Configuration.GetValue("Gateway:EnforceOwnership", persistenceProvider.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)))
{
    builder.Services.AddSingleton(services => new GatewayExecutionIdentity(GatewayIdentity.Resolve(builder.Configuration),
        services.GetService<EdgeDataStore>()?.ExecutionSession() ?? Guid.NewGuid().ToString("N"),
        TimeSpan.FromSeconds(builder.Configuration.GetValue("Gateway:OfflineLeaseSeconds", 259_200))));
    builder.Services.AddScoped<ICommandDispatchGuard, GatewayCommandDispatchGuard>();
}
builder.Services.AddHostedService<IngestionWorker>();
builder.Services.AddHostedService<GatewayWorker>();
builder.Services.AddHostedService<GatewayRuntimeReporterWorker>();
builder.Services.AddHostedService<DeviceCommissioningWorker>();
if (builder.Configuration.GetValue("Drivers:AllowRemoteUpdates", false))
    builder.Services.AddHostedService<DriverDeploymentWorker>();
if (builder.Configuration.GetValue("Commands:Enabled", true))
    builder.Services.AddHostedService<GatewayCommandDispatcherWorker>();

var mqttEnabled = builder.Configuration.GetValue("Mqtt:Enabled", false);
if (mqttEnabled)
{
    builder.Services.AddSingleton(new MqttIngressOptions(
        builder.Configuration["Mqtt:Host"] ?? string.Empty,
        builder.Configuration.GetValue("Mqtt:Port", 8883),
        builder.Configuration["Mqtt:ClientId"] ?? "iot-platform-gateway",
        builder.Configuration["Mqtt:Username"],
        builder.Configuration["Mqtt:Password"],
        builder.Configuration.GetValue("Mqtt:UseTls", true),
        builder.Configuration["Mqtt:TopicFilter"] ?? "iot/v1/+/+/messages"));
    builder.Services.AddSingleton<IMqttEnvelopeDecoder, JsonMqttEnvelopeDecoder>();
    builder.Services.AddSingleton<IMqttEnvelopeProcessor, ValidatingMqttEnvelopeProcessor>();
    builder.Services.AddSingleton<IMqttIngressObserver, LoggingMqttIngressObserver>();
    builder.Services.AddSingleton<MqttCommandResultHandler>();
    builder.Services.AddSingleton<MqttIngressAdapter>();
    builder.Services.AddSingleton<IMqttCommandPublisher>(services => services.GetRequiredService<MqttIngressAdapter>());
    builder.Services.AddHostedService<MqttWorker>();
}
builder.Services.AddSingleton<ICommandTransport>(services => new RoutedCommandTransport(
    services.GetRequiredService<DeviceDriverCoordinator>(),
    services.GetRequiredService<IServiceScopeFactory>(),
    services.GetService<IMqttCommandPublisher>()));

await builder.Build().RunAsync();

namespace IoTPlatform.DeviceGateway
{
    internal sealed class GatewayWorker(
        DriverRuntimeManager runtime,
        DeviceDriverCoordinator coordinator,
        ILogger<GatewayWorker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            logger.LogInformation(
                "Device gateway started with bounded ingestion and {DriverCount} registered driver manifests.",
                runtime.ListManifests().Count);
            await coordinator.RunAsync(stoppingToken);
        }
    }

    internal sealed class IngestionWorker(
        BoundedIngestionPipeline pipeline,
        IServiceScopeFactory scopeFactory) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => pipeline.RunWithReceiptsAsync(async (messages, token) =>
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var ingestion = scope.ServiceProvider.GetRequiredService<TelemetryIngestionService>();
            return await ingestion.IngestBatchAsync(messages, token);
        }, stoppingToken);
    }

    internal sealed class MqttWorker(MqttIngressAdapter adapter) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => adapter.RunAsync(stoppingToken);
    }

    internal sealed class GatewayRuntimeReporterWorker(
        DriverRuntimeManager runtime,
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<GatewayRuntimeReporterWorker> logger, EdgeDataStore? edgeStore = null,
        EdgeConfigurationProvider? edgeConfiguration = null) : BackgroundService
    {
        private readonly DateTimeOffset _startedAt = timeProvider.GetUtcNow();
        private readonly string _gatewayId = GatewayIdentity.Resolve(configuration);
        private TimeSpan _lastProcessorTime = Process.GetCurrentProcess().TotalProcessorTime;
        private DateTimeOffset _lastCpuSampleAt = timeProvider.GetUtcNow();
        private double _lastStoreLatencyMilliseconds;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            do
            {
                try
                {
                    await ReportAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    logger.LogWarning("Runtime report for gateway {GatewayId} is deferred ({ErrorType}).", _gatewayId, exception.GetType().Name);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        private async Task ReportAsync(CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var heartbeatAt = timeProvider.GetUtcNow();
            var manifests = runtime.ListManifests().Select(manifest => new GatewayDriverManifestReport(
                manifest.DriverId,
                manifest.Version,
                manifest.Protocol,
                manifest.Vendor,
                manifest.Capabilities.Order(StringComparer.Ordinal).ToArray(),
                manifest.TransportTypes.Order(StringComparer.Ordinal).ToArray(),
                manifest.Models,
                manifest.PlatformContractRange,
                manifest.TransportConfigSchema,
                manifest.DeviceConfigSchema,
                manifest.IsolationMode.ToString(),
                new GatewayDriverResourceLimitsReport(
                    manifest.ResourceLimits.MaxInstances,
                    manifest.ResourceLimits.MaxConcurrentOperations,
                    manifest.ResourceLimits.OperationTimeoutMilliseconds,
                    manifest.ResourceLimits.PushBufferCapacity),
                manifest.License,
                manifest.Support,
                manifest.Certification is null
                    ? null
                    : new GatewayDriverCertificationReport(
                        manifest.Certification.Level,
                        manifest.Certification.VerifiedAt,
                        manifest.Certification.EvidenceReference,
                        manifest.Certification.VerifiedScenarios,
                        manifest.Certification.PendingScenarios))).ToArray();
            var instances = runtime.ListSnapshots().Select(snapshot => new GatewayDriverInstanceReport(
                snapshot.InstanceId,
                snapshot.DeviceId,
                snapshot.DriverId,
                snapshot.DriverVersion,
                snapshot.State.ToString(),
                snapshot.Operations,
                snapshot.Failures,
                snapshot.Timeouts,
                snapshot.DroppedPushMessages,
                snapshot.ActiveOperations,
                snapshot.StartedAt,
                snapshot.LastError)).ToArray();
            var host = CaptureHostMetrics(heartbeatAt);
            await using var scope = scopeFactory.CreateAsyncScope();
            var stopwatch = Stopwatch.StartNew();
            await scope.ServiceProvider.GetRequiredService<IGatewayRuntimeStore>().UpsertAsync(
                new GatewayRuntimeReport(
                    _gatewayId,
                    _startedAt,
                    heartbeatAt,
                    manifests,
                    instances,
                    host,
                    configuration.GetValue("Drivers:AllowRemoteUpdates", false) && !string.IsNullOrWhiteSpace(configuration["Drivers:ManagedDirectory"]),
                    configuration.GetSection("Drivers:UpdateTenantIds").GetChildren().Select(value => Guid.TryParse(value.Value, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToArray(), edgeStore?.Report(edgeConfiguration?.Offline == true))
                { MessagingEnabled = configuration.GetValue("Mqtt:Enabled", false) },
                timeout.Token);
            stopwatch.Stop();
            _lastStoreLatencyMilliseconds = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2);
        }

        private GatewayHostMetrics CaptureHostMetrics(DateTimeOffset now)
        {
            using var process = Process.GetCurrentProcess();
            var processorTime = process.TotalProcessorTime;
            var elapsed = now - _lastCpuSampleAt;
            var cpu = elapsed > TimeSpan.Zero
                ? (processorTime - _lastProcessorTime).TotalMilliseconds / elapsed.TotalMilliseconds / Math.Max(1, Environment.ProcessorCount) * 100d
                : 0d;
            _lastProcessorTime = processorTime;
            _lastCpuSampleAt = now;
            var (diskTotal, diskFree) = ReadDiskCapacity();
            return new GatewayHostMetrics(
                Environment.MachineName,
                RuntimeInformation.OSDescription,
                RuntimeInformation.OSArchitecture.ToString(),
                RuntimeInformation.ProcessArchitecture.ToString(),
                Environment.ProcessId,
                Environment.ProcessorCount,
                Math.Round(Math.Clamp(cpu, 0d, 100d), 2),
                process.WorkingSet64,
                GC.GetTotalMemory(forceFullCollection: false),
                diskTotal,
                diskFree,
                Math.Max(0, (long)(now - _startedAt).TotalSeconds),
                (int)TimeZoneInfo.Local.GetUtcOffset(now).TotalMinutes,
                _lastStoreLatencyMilliseconds);
        }

        private static (long? Total, long? Free) ReadDiskCapacity()
        {
            try
            {
                var root = Path.GetPathRoot(AppContext.BaseDirectory);
                if (string.IsNullOrWhiteSpace(root)) return (null, null);
                var drive = new DriveInfo(root);
                return drive.IsReady ? (drive.TotalSize, drive.AvailableFreeSpace) : (null, null);
            }
            catch (IOException) { return (null, null); }
            catch (UnauthorizedAccessException) { return (null, null); }
        }

    }
}
