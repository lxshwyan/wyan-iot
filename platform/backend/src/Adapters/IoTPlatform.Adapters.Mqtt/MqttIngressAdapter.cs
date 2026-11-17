using System.Buffers;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Telemetry;
using MQTTnet;
using MQTTnet.Packets;
using MQTTnet.Protocol;

namespace IoTPlatform.Adapters.Mqtt;

public sealed record MqttIngressOptions(
    string Host,
    int Port,
    string ClientId,
    string? Username,
    string? Password,
    bool UseTls,
    string TopicFilter = "iot/v1/+/+/messages")
{
    public MqttIngressOptions Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Port is < 1 or > 65_535 || string.IsNullOrWhiteSpace(ClientId))
            throw new InvalidOperationException("MQTT Host, Port and ClientId are required.");
        if (!UseTls && Port != 1883)
            throw new InvalidOperationException("Non-TLS MQTT is only allowed on the explicit local-development port 1883.");
        return this;
    }
}

public interface IMqttEnvelopeDecoder
{
    DeviceMessageEnvelope Decode(string topic, ReadOnlyMemory<byte> payload, DateTimeOffset receivedAt);
}

public sealed record MqttDeviceIdentity(string KeyId, string Secret);

public interface IMqttEnvelopeProcessor
{
    ValueTask ProcessAsync(
        DeviceMessageEnvelope envelope,
        MqttDeviceIdentity identity,
        CancellationToken cancellationToken = default);

    ValueTask ProcessAsync(DeviceMessageEnvelope envelope, MqttDeviceIdentity identity,
        IMqttIngressTrace? trace, CancellationToken cancellationToken = default) => ProcessAsync(envelope, identity, cancellationToken);
}

public interface IMqttIngressTrace : IAsyncDisposable
{
    void Identify(DeviceMessageEnvelope envelope, bool verified);
    void Start(string stage);
    void Complete(object? input = null, object? output = null, string outcome = "Succeeded");
    void Fail(string code, string message);
    ValueTask FinishAsync(string state, CancellationToken cancellationToken = default);
}

public interface IMqttCommandPublisher
{
    bool IsConnected { get; }

    ValueTask PublishAsync(
        string topic,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default);
}

public sealed class MqttMessageIgnoredException(string message) : Exception(message);

public sealed class MqttMessageRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public interface IMqttIngressObserver
{
    ValueTask<IMqttIngressTrace?> BeginAsync(string topic, MqttDeviceIdentity? identity,
        DateTimeOffset receivedAt, CancellationToken cancellationToken = default) => ValueTask.FromResult<IMqttIngressTrace?>(null);

    ValueTask OnRejectedAsync(
        string topic,
        string? messageId,
        string code,
        string reason,
        CancellationToken cancellationToken = default);
}

public sealed class JsonMqttEnvelopeDecoder : IMqttEnvelopeDecoder
{
    public DeviceMessageEnvelope Decode(string topic, ReadOnlyMemory<byte> payload, DateTimeOffset receivedAt)
    {
        IngestDeviceMessageRequest request;
        try
        {
            request = JsonSerializer.Deserialize<IngestDeviceMessageRequest>(payload.Span, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new JsonException("MQTT envelope is empty.");
        }
        catch (JsonException exception)
        {
            throw new DomainRuleException("mqtt.payload_invalid", $"MQTT payload is invalid JSON: {exception.Message}");
        }

        var segments = topic.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 5 || segments[0] != "iot" || segments[1] != "v1" || segments[4] != "messages"
            || !Guid.TryParse(segments[2], out var tenantId) || !Guid.TryParse(segments[3], out var deviceId)
            || tenantId != request.TenantId || deviceId != request.DeviceId)
        {
            throw new DomainRuleException("mqtt.topic_identity_mismatch", "MQTT topic tenant/device identity does not match the payload.");
        }

        if (!Enum.TryParse<DeviceMessageSource>(request.Source, true, out var source)
            || source is not (DeviceMessageSource.Device or DeviceMessageSource.Gateway))
            throw new DomainRuleException("telemetry.source_invalid", "设备上报仅允许Device或Gateway来源。");
        return new DeviceMessageEnvelope(
            request.SchemaVersion,
            request.MessageId,
            request.TenantId,
            request.DeviceId,
            request.GatewayId,
            request.ProfileId,
            request.ProfileVersion,
            Parse<DeviceMessageKind>(request.Kind, "telemetry.kind_invalid"),
            source,
            request.ObservedAt,
            receivedAt,
            request.Sequence,
            Parse<TelemetryQuality>(request.Quality, "telemetry.quality_invalid"),
            string.IsNullOrWhiteSpace(request.CorrelationId) ? request.MessageId : request.CorrelationId,
            request.Payload,
            request.EventType);
    }

    private static T Parse<T>(string value, string code) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new DomainRuleException(code, $"Invalid {typeof(T).Name} value.");
}

public sealed class MqttIngressAdapter(
    MqttIngressOptions options,
    IMqttEnvelopeDecoder decoder,
    IMqttEnvelopeProcessor processor,
    IMqttIngressObserver observer,
    TimeProvider timeProvider) : IMqttCommandPublisher, IDisposable
{
    private readonly MqttClientFactory _factory = new();
    private readonly MQTTnet.IMqttClient _client = new MqttClientFactory().CreateMqttClient();

    public bool IsConnected => _client.IsConnected;

    public async ValueTask PublishAsync(
        string topic,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(topic))
            throw new ArgumentException("MQTT command topic is required.", nameof(topic));
        if (!_client.IsConnected)
            throw new InvalidOperationException("MQTT command transport is not connected to the broker.");
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload.ToArray())
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(false)
            .Build();
        await _client.PublishAsync(message, cancellationToken);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var validated = options.Validate();
        _client.ApplicationMessageReceivedAsync += async eventArgs =>
        {
            eventArgs.AutoAcknowledge = false;
            DeviceMessageEnvelope? envelope = null;
            MqttDeviceIdentity? identity = null;
            try { identity = ReadIdentity(eventArgs.ApplicationMessage.UserProperties); }
            catch (DomainRuleException) { }
            var receivedAt = timeProvider.GetUtcNow();
            await using var trace = await observer.BeginAsync(eventArgs.ApplicationMessage.Topic, identity, receivedAt, cancellationToken);
            try
            {
                trace?.Start("Decode");
                envelope = decoder.Decode(eventArgs.ApplicationMessage.Topic, eventArgs.ApplicationMessage.Payload.ToArray(), receivedAt);
                trace?.Identify(envelope, false);
                trace?.Complete(input: envelope.Payload);
                trace?.Start("Authenticate");
                identity ??= ReadIdentity(eventArgs.ApplicationMessage.UserProperties);
                await processor.ProcessAsync(envelope, identity, trace, cancellationToken);
                if (trace is not null) await trace.FinishAsync("Stored", cancellationToken);
            }
            catch (MqttMessageIgnoredException exception)
            {
                trace?.Complete(output: new { reason = exception.Message }, outcome: "Ignored");
                if (trace is not null) await trace.FinishAsync("Ignored", cancellationToken);
            }
            catch (MqttMessageRejectedException exception)
            {
                trace?.Fail(exception.Code, exception.Message);
                if (trace is not null) await trace.FinishAsync("Rejected", cancellationToken);
                await observer.OnRejectedAsync(eventArgs.ApplicationMessage.Topic, envelope?.MessageId,
                    exception.Code, exception.Message, cancellationToken);
                await eventArgs.AcknowledgeAsync(cancellationToken);
                return;
            }
            catch (DomainRuleException exception)
            {
                trace?.Fail(exception.ErrorCode, exception.Message);
                if (trace is not null) await trace.FinishAsync("Rejected", cancellationToken);
                await observer.OnRejectedAsync(eventArgs.ApplicationMessage.Topic, envelope?.MessageId,
                    exception.ErrorCode, exception.Message, cancellationToken);
                await eventArgs.AcknowledgeAsync(cancellationToken);
                return;
            }
            catch (Exception exception)
            {
                trace?.Fail("pipeline.persist_failed", exception is OperationCanceledException ? "接收处理已中断，结果需核对。" : "处理或持久化失败，消息尚未确认。");
                if (trace is not null) await trace.FinishAsync("Failed", CancellationToken.None);
                throw;
            }
            await eventArgs.AcknowledgeAsync(cancellationToken);
        };

        var builder = new MqttClientOptionsBuilder()
            .WithClientId(validated.ClientId)
            .WithTcpServer(validated.Host, validated.Port)
            .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V500)
            .WithCleanSession(false);
        if (!string.IsNullOrWhiteSpace(validated.Username))
            builder.WithCredentials(validated.Username, validated.Password);
        if (validated.UseTls)
            builder.WithTlsOptions(tls => tls.UseTls());
        var clientOptions = builder.Build();
        var subscribeOptions = _factory.CreateSubscribeOptionsBuilder()
            .WithTopicFilter(filter => filter.WithTopic(validated.TopicFilter).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
            .Build();

        var retry = TimeSpan.FromSeconds(1);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!_client.IsConnected)
                {
                    await _client.ConnectAsync(clientOptions, cancellationToken);
                    await _client.SubscribeAsync(subscribeOptions, cancellationToken);
                    retry = TimeSpan.FromSeconds(1);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(retry, cancellationToken);
                retry = TimeSpan.FromSeconds(Math.Min(retry.TotalSeconds * 2, 30));
            }
        }

        if (_client.IsConnected)
            await _client.DisconnectAsync(_factory.CreateClientDisconnectOptionsBuilder().Build(), CancellationToken.None);
    }

    public void Dispose() => _client.Dispose();

    private static MqttDeviceIdentity ReadIdentity(IEnumerable<MqttUserProperty>? properties)
    {
        var values = (properties ?? []).GroupBy(property => property.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Last().ReadValueAsString(),
                StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue("iot-key-id", out var keyId)
            || string.IsNullOrWhiteSpace(keyId)
            || !values.TryGetValue("iot-device-secret", out var secret)
            || string.IsNullOrWhiteSpace(secret))
        {
            throw new DomainRuleException(
                "mqtt.device_credentials_required",
                "MQTT v5 message requires iot-key-id and iot-device-secret user properties.");
        }

        return new MqttDeviceIdentity(keyId.Trim(), secret);
    }
}
