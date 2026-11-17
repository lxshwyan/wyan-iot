using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Mqtt;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.DeviceGateway;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class MqttIngressSecurityTests
{
    [Fact]
    public void Decoder_accepts_the_documented_wire_envelope()
    {
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = "1.0",
            messageId = "mqtt-wire-1",
            tenantId,
            deviceId,
            gatewayId = (Guid?)null,
            profileId,
            profileVersion = 1,
            kind = "Telemetry",
            source = "Device",
            observedAt = DateTimeOffset.UtcNow,
            sequence = (long?)1,
            quality = "Good",
            correlationId = "mqtt-wire-1",
            payload = new { temperature = 23.5 },
        });

        var decoded = new JsonMqttEnvelopeDecoder().Decode(
            $"iot/v1/{tenantId}/{deviceId}/messages",
            payload,
            DateTimeOffset.UtcNow);

        Assert.Equal("mqtt-wire-1", decoded.MessageId);
        Assert.Equal(23.5, decoded.Payload["temperature"].GetDouble());
    }

    [Fact]
    public async Task Authenticated_registered_message_is_persisted_and_invalid_identity_or_point_is_rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var products = new InMemoryProductProfileStore();
        var temperature = PointDefinition.Create(
            "temperature",
            "Temperature",
            CapabilityDataType.Decimal,
            PointAccessMode.Read,
            samplingMode: SamplingMode.Push);
        await products.AddAsync(ProductProfile.CreateDraft(
            profileId, profileId, tenantId, "MQTT sensor", "Test", "MQTT-1", 1,
            "mqtt.normalized", "1.x", "{}", "{}", [temperature], [], [], null, "1.x", now).Publish(now));

        var deviceStore = new InMemoryDeviceStore();
        var credentialStore = new InMemoryDeviceCredentialStore();
        var connectionStore = new InMemoryDeviceConnectionStateStore();
        var services = new ServiceCollection();
        services.AddSingleton<IIdGenerator, SystemIdGenerator>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IProductProfileStore>(products);
        services.AddSingleton<IDeviceStore>(deviceStore);
        services.AddSingleton<IDeviceCredentialStore>(credentialStore);
        services.AddSingleton<IDeviceConnectionStateStore>(connectionStore);
        services.AddScoped<ProductProfileService>();
        services.AddScoped<DeviceService>();
        services.AddSingleton<IMessageDeduplicationStore>(new InMemoryMessageDeduplicationStore(TimeProvider.System));
        var latest = new InMemoryLatestDeviceStateStore();
        services.AddSingleton<ILatestDeviceStateStore>(latest);
        services.AddSingleton<IDeviceShadowStore, InMemoryDeviceShadowStore>();
        services.AddSingleton<ITelemetryTimeSeriesStore, InMemoryTelemetryTimeSeriesStore>();
        services.AddSingleton<IDeviceEventStore, InMemoryDeviceEventStore>();
        services.AddSingleton<IPlatformRealtimePublisher, NullPlatformRealtimePublisher>();
        services.AddSingleton<ITelemetryMessageObserver, NullTelemetryMessageObserver>();
        services.AddScoped<TelemetryIngestionService>();
        var commands = new InMemoryCommandStore();
        services.AddSingleton<ICommandStore>(commands);
        services.AddSingleton<IBatchCommandStore, InMemoryBatchCommandStore>();
        services.AddSingleton<ICommandResultObserver, NullCommandResultObserver>();
        services.AddSingleton<ICommandStateCommitter>(serviceProvider =>
            new ObservingCommandStateCommitter(
                serviceProvider.GetRequiredService<ICommandStore>(),
                serviceProvider.GetRequiredService<ICommandResultObserver>()));
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        Device device;
        IssuedDeviceCredential credential;
        await using (var scope = provider.CreateAsyncScope())
        {
            var deviceService = scope.ServiceProvider.GetRequiredService<DeviceService>();
            device = await deviceService.CreateAsync(new CreateDeviceCommand(
                tenantId, profileId, null, "MQTT sensor 1", "mqtt-sensor-1"));
            credential = await deviceService.IssueCredentialAsync(
                tenantId, device.Id, DeviceCredentialType.ApiToken, "mqtt-primary", now.AddHours(1));
            device = await deviceService.ActivateAsync(tenantId, device.Id, device.Revision);
        }

        var pipeline = new BoundedIngestionPipeline(10, 5);
        var processor = new ValidatingMqttEnvelopeProcessor(
            provider.GetRequiredService<IServiceScopeFactory>(),
            pipeline,
            new MqttCommandResultHandler(
                provider.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var runner = pipeline.RunAsync(async (messages, token) =>
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TelemetryIngestionService>()
                .IngestBatchAsync(messages, token);
        }, cancellation.Token);
        var message = Message(tenantId, device.Id, profileId, "mqtt-secure-1", "temperature", 23.5);

        var authentication = await Assert.ThrowsAsync<MqttMessageRejectedException>(async () =>
            await processor.ProcessAsync(message, new MqttDeviceIdentity("mqtt-primary", "wrong")));
        Assert.Equal("device.authentication_failed", authentication.Code);
        var invalidPoint = await Assert.ThrowsAsync<MqttMessageRejectedException>(async () =>
            await processor.ProcessAsync(
                Message(tenantId, device.Id, profileId, "mqtt-secure-2", "not.declared", 1),
                new MqttDeviceIdentity("mqtt-primary", credential.Secret)));
        Assert.Equal("telemetry.point_not_defined", invalidPoint.Code);

        await processor.ProcessAsync(
            message,
            new MqttDeviceIdentity("mqtt-primary", credential.Secret),
            cancellation.Token);

        Assert.Equal(23.5, Assert.Single(await latest.GetAsync(tenantId, device.Id)).Value.GetDouble());
        Assert.Equal(
            DeviceConnectivity.Online,
            (await connectionStore.FindAsync(tenantId, device.Id))?.Connectivity);

        var unassignedConfiguration = new EdgeConfigurationProvider(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EdgeConfigurationProvider>.Instance,
            identity: new GatewayExecutionIdentity("another-site", "another-installation", TimeSpan.FromMinutes(1)));
        var otherSite = new ValidatingMqttEnvelopeProcessor(provider.GetRequiredService<IServiceScopeFactory>(), pipeline, configurationProvider: unassignedConfiguration);
        await Assert.ThrowsAsync<MqttMessageIgnoredException>(async () => await otherSite.ProcessAsync(message with { MessageId = "other-site-must-ignore" }, new("mqtt-primary", credential.Secret)));
        Assert.Equal("mqtt-secure-1", Assert.Single(await latest.GetAsync(tenantId, device.Id)).MessageId);

        var definition = FunctionDefinition.Create(
            "fan.set", "Set fan", "{}", CommandRiskLevel.Medium, "device", 5_000,
            OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.DeviceAcknowledged);
        var command = DeviceCommand.Create(
            Guid.NewGuid(), tenantId, device.Id, profileId, definition,
            JsonSerializer.SerializeToElement(new { enabled = true }),
            "mqtt-reply-command-0001", "trace-1", now, now.AddSeconds(4));
        var sent = command.BeginDispatch(now).ApplyResult(new CommandTransportResult(
            true, false, false, new Dictionary<string, JsonElement>(), PendingDeviceReply: true), now);
        await commands.AddAsync(sent);
        await processor.ProcessAsync(
            CommandResultMessage(tenantId, device.Id, profileId, sent.Id),
            new MqttDeviceIdentity("mqtt-primary", credential.Secret),
            cancellation.Token);

        var completed = await commands.FindAsync(tenantId, sent.Id);
        Assert.NotNull(completed);
        Assert.Equal(DeviceCommandStatus.Succeeded, completed.Status);
        Assert.True(completed.Output["enabled"].GetBoolean());

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner);
    }

    private static DeviceMessageEnvelope Message(
        Guid tenantId,
        Guid deviceId,
        Guid profileId,
        string messageId,
        string pointId,
        double value) => new(
        "1.0",
        messageId,
        tenantId,
        deviceId,
        null,
        profileId,
        1,
        DeviceMessageKind.Telemetry,
        DeviceMessageSource.Device,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        1,
        TelemetryQuality.Good,
        messageId,
        new Dictionary<string, JsonElement> { [pointId] = JsonSerializer.SerializeToElement(value) });

    private static DeviceMessageEnvelope CommandResultMessage(
        Guid tenantId,
        Guid deviceId,
        Guid profileId,
        Guid commandId) => new(
        "1.0",
        $"command-result-{commandId:N}",
        tenantId,
        deviceId,
        null,
        profileId,
        1,
        DeviceMessageKind.CommandResult,
        DeviceMessageSource.Device,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        2,
        TelemetryQuality.Good,
        commandId.ToString("D"),
        new Dictionary<string, JsonElement>
        {
            ["commandId"] = JsonSerializer.SerializeToElement(commandId),
            ["accepted"] = JsonSerializer.SerializeToElement(true),
            ["deviceAcknowledged"] = JsonSerializer.SerializeToElement(true),
            ["stateConfirmed"] = JsonSerializer.SerializeToElement(false),
            ["code"] = JsonSerializer.SerializeToElement("device.accepted"),
            ["message"] = JsonSerializer.SerializeToElement("Command applied."),
            ["output"] = JsonSerializer.SerializeToElement(new { enabled = true }),
        });
}
