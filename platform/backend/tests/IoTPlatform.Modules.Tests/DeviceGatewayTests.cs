using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.DeviceGateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class DeviceGatewayTests
{
    [Fact]
    public async Task Active_simulator_device_is_polled_and_control_uses_readback_confirmation()
    {
        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var tenants = new InMemoryTenantAccessStore();
        await tenants.CreateTenantWithOwnerAsync(
            Tenant.Create(tenantId, "Gateway test", now),
            TenantMembership.Create(tenantId, "owner", TenantRole.Owner, now));
        var products = new InMemoryProductProfileStore();
        var temperature = PointDefinition.Create(
            "temperature", "Temperature", CapabilityDataType.Decimal, PointAccessMode.Read,
            samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 100, address: "holding:1");
        var doorState = PointDefinition.Create(
            "door.state", "Door state", CapabilityDataType.String, PointAccessMode.Read,
            samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 100, address: "coil:1");
        var openDoor = FunctionDefinition.Create(
            "door.open", "Open", "{}", CommandRiskLevel.High, "device", 5_000,
            OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "door.state == open");
        var profile = ProductProfile.CreateDraft(
            profileId, profileId, tenantId, "Controller", "Simulator", "SIM-1", 1,
            "core.simulator", "1.x", "{}", "{}", [doorState, temperature], [openDoor], [],
            null, "1.x", now).Publish(now);
        await products.AddAsync(profile);
        var devices = new InMemoryDeviceStore();
        var device = Device.Register(
                deviceId,
                tenantId,
                profileId,
                null,
                "Controller 1",
                "sim-1",
                DeviceKind.Device,
                "{}",
                "{}",
                now,
                DeviceConnectionMode.DriverManaged)
            .Activate(now, false);
        await devices.AddAsync(device);

        var connections = new InMemoryDeviceConnectionStateStore();
        var latest = new InMemoryLatestDeviceStateStore();
        var pipeline = new BoundedIngestionPipeline(100, 10);
        var diagnosticStore = new InMemoryDeviceDiagnosticStore();
        var diagnosticService = new DeviceDiagnosticService(
            diagnosticStore, new SystemIdGenerator(), TimeProvider.System);
        var diagnosticSession = await diagnosticService.StartAsync(
            tenantId, deviceId, "operator", 300, 100);
        var services = new ServiceCollection();
        var pipelineDocuments = new InMemoryPlatformDocumentStore();
        services.AddSingleton<IPlatformDocumentStore>(pipelineDocuments);
        services.AddSingleton(new DataPipelineOptions()); services.AddSingleton<DataPipelineSampling>();
        services.AddScoped<DataPipelineDiagnostics>();
        services.AddSingleton<ITenantAccessStore>(tenants);
        services.AddSingleton<IProductProfileStore>(products);
        services.AddSingleton<IDeviceStore>(devices);
        services.AddSingleton<IDeviceConnectionStateStore>(connections);
        services.AddSingleton<IMessageDeduplicationStore>(new InMemoryMessageDeduplicationStore(TimeProvider.System));
        services.AddSingleton<ILatestDeviceStateStore>(latest);
        services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>();
        services.AddSingleton<ITelemetryTimeSeriesStore, InMemoryTelemetryTimeSeriesStore>();
        services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlatformRealtimePublisher, NullPlatformRealtimePublisher>();
        services.AddSingleton<ITelemetryMessageObserver, NullTelemetryMessageObserver>();
        services.AddSingleton<IIdGenerator, SystemIdGenerator>();
        services.AddSingleton<IDeviceDiagnosticStore>(diagnosticStore);
        services.AddScoped<DeviceDiagnosticCaptureService>();
        services.AddScoped<TelemetryIngestionService>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var runtime = new DriverRuntimeManager();
        runtime.Register(new SimulatorDriverFactory(new SimulatorOptions(SimulatorMode.Poll, TimeSpan.FromMilliseconds(100))));
        await using var coordinator = new DeviceDriverCoordinator(
            runtime, provider.GetRequiredService<IServiceScopeFactory>(), pipeline, TimeProvider.System,
            NullLogger<DeviceDriverCoordinator>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ingestionTask = pipeline.RunAsync(async (messages, token) =>
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TelemetryIngestionService>().IngestBatchAsync(messages, token);
        }, cancellation.Token);
        var coordinatorTask = coordinator.RunAsync(cancellation.Token);

        IReadOnlyList<LatestPointValue> values = [];
        for (var attempt = 0; attempt < 30 && values.Count == 0; attempt++)
        {
            await Task.Delay(100, cancellation.Token);
            values = await latest.GetAsync(tenantId, deviceId, cancellation.Token);
        }
        Assert.Contains(values, value => value.PointId == "temperature");
        Assert.Equal(DeviceConnectivity.Online, (await connections.FindAsync(tenantId, deviceId, cancellation.Token))?.Connectivity);

        var command = DeviceCommand.Create(
            Guid.NewGuid(), tenantId, deviceId, profileId, openDoor,
            JsonDocument.Parse("{}").RootElement.Clone(), "gateway-command-0001", "gateway-test",
            TimeProvider.System.GetUtcNow(), null);
        var result = await coordinator.DispatchAsync(command, cancellation.Token);
        Assert.True(result.Accepted);
        Assert.True(result.StateConfirmed);
        Assert.Equal("open", result.Output["readbackValue"].GetString());
        var commandTrace = (await pipelineDocuments.QueryAsync(tenantId, DataPipelineDiagnostics.Kind, new(ParentId: deviceId)))
            .Items.Select(row => row.Read<DataPipelineRecord>()).Single(row => row.Direction == "Downlink");
        Assert.Equal("CommandSucceeded", commandTrace.State);
        Assert.Equal(command.Id.ToString("N"), commandTrace.MessageId);
        Assert.Contains(commandTrace.Steps, step => step.Stage == "Send" && step.Outcome == "Succeeded");
        Assert.Contains(commandTrace.Steps, step => step.Stage == "Readback" && step.Outcome == "Succeeded");

        var traces = await diagnosticService.ListTracesAsync(tenantId, diagnosticSession.Id, cancellation.Token);
        Assert.Contains(traces, item => item.OperationKind == DeviceDiagnosticOperationKind.Poll
            && item.DecodedPayload is not null && item.TransformedPayload is not null);
        Assert.Contains(traces, item => item.OperationKind == DeviceDiagnosticOperationKind.Command
            && item.CorrelationId == command.Id.ToString("N"));
        Assert.Contains(traces, item => item.OperationKind == DeviceDiagnosticOperationKind.Readback
            && item.CorrelationId == command.Id.ToString("N"));

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinatorTask);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ingestionTask);
    }
}
