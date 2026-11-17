using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.BuildingBlocks.Observability;
using Microsoft.AspNetCore.DataProtection;
using MQTTnet;
using MQTTnet.Protocol;
using Npgsql;
using StackExchange.Redis;

namespace IoTPlatform.WebApi;

internal sealed class DataProtectionIntegrationSecretProtector(IDataProtectionProvider provider) : IIntegrationSecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("IoTPlatform.Webhooks.SigningSecret.v1");
    public string Protect(string secret) => _protector.Protect(secret);
    public string Unprotect(string protectedSecret) => _protector.Unprotect(protectedSecret);
}

internal sealed class HttpWebhookTransport(IHttpClientFactory clients) : IWebhookTransport
{
    public async ValueTask<WebhookTransportResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, request.Endpoint)
        {
            Content = new StringContent(request.Body, Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Headers.TryAddWithoutValidation("X-IoT-Delivery-Id", request.DeliveryId.ToString());
        message.Headers.TryAddWithoutValidation("X-IoT-Event-Type", request.EventType);
        message.Headers.TryAddWithoutValidation("X-IoT-Timestamp", request.Timestamp);
        message.Headers.TryAddWithoutValidation("X-IoT-Signature", request.Signature);
        using var response = await clients.CreateClient("webhooks").SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var accepted = (int)response.StatusCode is >= 200 and < 300;
        return new WebhookTransportResult(accepted, (int)response.StatusCode, accepted ? null : response.ReasonPhrase);
    }

    internal static async ValueTask<Stream> ConnectSafeAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(IsForbidden))
            throw new IOException("Webhook endpoint resolved to a forbidden network.");
        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                lastError = exception;
                socket.Dispose();
            }
        }
        throw new IOException("Webhook endpoint could not be reached through an allowed address.", lastError);
    }

    internal static bool IsForbidden(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && (address.Equals(IPAddress.IPv6Any) || (address.GetAddressBytes()[0] & 0xfe) == 0xfc)) return true;
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return true;
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] is 0 or 10 or 127 or >= 224 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 169 && bytes[1] == 254);
    }
}

internal sealed class PlatformTelemetryObserver(
    RuleEngine ruleEngine, PositionHistoryService positions,
    WebhookService webhooks,
    DataSinkService dataSinks) : ITelemetryMessageObserver
{
    public async ValueTask OnAcceptedAsync(DeviceMessageEnvelope message, IngestionReceipt receipt, CancellationToken cancellationToken = default)
    {
        PlatformObservability.RecordTelemetry(receipt.Duplicate, receipt.Late);
        await positions.OnTelemetryAsync(message, cancellationToken);
        if (!message.Backfill) await ruleEngine.EvaluateAsync(message, cancellationToken: cancellationToken);
        var integrationType = message.Kind == DeviceMessageKind.Event ? "device.event.received" : "telemetry.updated";
        var integrationEvent = new IntegrationEvent(
            message.MessageId,
            integrationType,
            message.TenantId,
            message.CorrelationId,
            message.ReceivedAt,
            JsonSerializer.SerializeToElement(new
            {
                messageId = message.MessageId,
                deviceId = message.DeviceId,
                gatewayId = message.GatewayId,
                profileId = message.ProfileId,
                profileVersion = message.ProfileVersion,
                kind = message.Kind.ToString(),
                eventType = message.EventType,
                source = message.Source.ToString(),
                observedAt = message.ObservedAt,
                sequence = message.Sequence,
                quality = message.Quality.ToString(),
                payload = message.Payload,
                pointMetadata = message.PointMetadata,
                late = receipt.Late,
                backfill = message.Backfill
            }));
        await webhooks.EnqueueAsync(integrationEvent, cancellationToken);
        await dataSinks.EnqueueAsync(integrationEvent, cancellationToken);
    }
}

internal sealed class PlatformCommandResultNotificationHandler(
    IPlatformRealtimePublisher realtime,
    WebhookService webhooks,
    DataSinkService dataSinks,
    TimeProvider timeProvider) : ICommandResultNotificationHandler
{
    public async ValueTask HandleAsync(DeviceCommand command, CancellationToken cancellationToken = default)
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            id = command.Id,
            deviceId = command.DeviceId,
            commandType = command.CommandType,
            status = command.Status.ToString(),
            resultCode = command.ResultCode,
            resultMessage = command.ResultMessage,
            output = command.Output,
            attemptCount = command.AttemptCount,
            completedAt = command.CompletedAt,
            revision = command.Revision,
        });
        var occurredAt = command.CompletedAt ?? timeProvider.GetUtcNow();
        await realtime.PublishAsync(new PlatformRealtimeEvent(
            command.TenantId, "command.updated", "command", command.Id,
            command.CorrelationId, occurredAt, data), cancellationToken);
        var integrationEvent = new IntegrationEvent(
            $"{command.Id:N}:{command.Revision}", "command.updated", command.TenantId,
            command.CorrelationId, occurredAt, data);
        await webhooks.EnqueueAsync(integrationEvent, cancellationToken);
        await dataSinks.EnqueueAsync(integrationEvent, cancellationToken);
    }
}

internal sealed class WebhookDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    IWebhookTransport transport,
    ILogger<WebhookDispatcherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var processed = await scope.ServiceProvider.GetRequiredService<WebhookService>().DispatchDueAsync(transport, 100, stoppingToken);
                PlatformObservability.RecordWebhooks(processed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { PlatformObservability.RecordWorkerFailure("webhook"); logger.LogError(exception, "Webhook delivery cycle failed."); }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}

internal sealed class DataSinkConfigurationValidator : IDataSinkConfigurationValidator
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string ValidateAndNormalize(DataSinkKind kind, JsonElement configuration)
    {
        if (configuration.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(configuration.GetRawText()) > 64 * 1024)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.configuration_invalid", "数据目标配置必须是小于 64 KiB 的 JSON 对象。");
        try
        {
            return kind switch
            {
                DataSinkKind.Mqtt => JsonSerializer.Serialize(Validate(configuration.Deserialize<MqttSinkConfiguration>(JsonOptions)!), JsonOptions),
                DataSinkKind.Redis => JsonSerializer.Serialize(Validate(configuration.Deserialize<RedisSinkConfiguration>(JsonOptions)!), JsonOptions),
                DataSinkKind.PostgreSql => JsonSerializer.Serialize(Validate(configuration.Deserialize<PostgreSqlSinkConfiguration>(JsonOptions)!), JsonOptions),
                _ => throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.kind_invalid", "数据目标类型无效。")
            };
        }
        catch (JsonException exception)
        {
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.configuration_invalid", $"数据目标配置无法解析：{exception.Message}");
        }
    }

    private static MqttSinkConfiguration Validate(MqttSinkConfiguration value)
    {
        if (string.IsNullOrWhiteSpace(value.Host) || value.Host.Length > 253 || value.Port is < 1 or > 65_535)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.mqtt_endpoint_invalid", "MQTT 主机或端口无效。");
        if (string.IsNullOrWhiteSpace(value.Topic) || value.Topic.Length > 512 || value.Topic.IndexOfAny(['#', '+', '\0']) >= 0)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.mqtt_topic_invalid", "MQTT 发布主题无效，不能包含通配符。");
        if (value.Qos is < 0 or > 2 || value.Username?.Length > 256 || value.Password?.Length > 2_048 || value.ClientId?.Length > 128)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.mqtt_options_invalid", "MQTT QoS 或认证参数无效。");
        return value with
        {
            Host = value.Host.Trim(),
            Topic = value.Topic.Trim(),
            Username = NormalizeOptional(value.Username),
            ClientId = NormalizeOptional(value.ClientId)
        };
    }

    private static RedisSinkConfiguration Validate(RedisSinkConfiguration value)
    {
        if (string.IsNullOrWhiteSpace(value.Host) || value.Host.Length > 253 || value.Port is < 1 or > 65_535)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.redis_endpoint_invalid", "Redis 主机或端口无效。");
        if (string.IsNullOrWhiteSpace(value.Channel) || value.Channel.Length > 512 || value.Channel.Contains('\0'))
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.redis_channel_invalid", "Redis Channel/Stream 名称无效。");
        if (value.Database is < 0 or > 1_024 || value.Mode is not ("pubsub" or "stream") || value.Username?.Length > 256 || value.Password?.Length > 2_048)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.redis_options_invalid", "Redis 模式、数据库或认证参数无效。");
        return value with
        {
            Host = value.Host.Trim(),
            Channel = value.Channel.Trim(),
            Mode = value.Mode.Trim().ToLowerInvariant(),
            Username = NormalizeOptional(value.Username)
        };
    }

    private static PostgreSqlSinkConfiguration Validate(PostgreSqlSinkConfiguration value)
    {
        if (string.IsNullOrWhiteSpace(value.ConnectionString) || value.ConnectionString.Length > 8_192)
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.database_connection_invalid", "PostgreSQL 连接字符串无效。");
        try { _ = new NpgsqlConnectionStringBuilder(value.ConnectionString); }
        catch (ArgumentException exception)
        {
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.database_connection_invalid", $"PostgreSQL 连接字符串无效：{exception.Message}");
        }
        if (!IsIdentifier(value.Schema) || !IsIdentifier(value.Table))
            throw new IoTPlatform.BuildingBlocks.Domain.DomainRuleException("data_sink.database_table_invalid", "PostgreSQL schema/table 只能使用字母、数字和下划线，且必须以字母或下划线开头。");
        return value with { Schema = value.Schema.Trim(), Table = value.Table.Trim() };
    }

    private static bool IsIdentifier(string value) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= 63
        && (char.IsLetter(value[0]) || value[0] == '_')
        && value.All(character => char.IsLetterOrDigit(character) || character == '_');
    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal sealed record MqttSinkConfiguration(
    string Host,
    int Port = 8883,
    bool Tls = true,
    string Topic = "iot/events/{eventType}",
    string? Username = null,
    string? Password = null,
    string? ClientId = null,
    int Qos = 1,
    bool Retain = false);

internal sealed record RedisSinkConfiguration(
    string Host,
    int Port = 6379,
    bool Tls = false,
    string Channel = "iot:events",
    string Mode = "stream",
    int Database = 0,
    string? Username = null,
    string? Password = null);

internal sealed record PostgreSqlSinkConfiguration(
    string ConnectionString,
    string Schema = "public",
    string Table = "iot_events");

internal sealed class ReliableDataSinkTransport : IDataSinkTransport, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<Guid, IMqttClient> _mqttClients = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _mqttLocks = new();
    private readonly ConcurrentDictionary<Guid, Lazy<Task<ConnectionMultiplexer>>> _redisConnections = new();

    public async ValueTask<DataSinkTransportResult> SendAsync(DataSinkDispatchRequest request, CancellationToken cancellationToken = default) =>
        request.Kind switch
        {
            DataSinkKind.Mqtt => await SendMqttAsync(request, cancellationToken),
            DataSinkKind.Redis => await SendRedisAsync(request, cancellationToken),
            DataSinkKind.PostgreSql => await SendPostgreSqlAsync(request, cancellationToken),
            _ => new DataSinkTransportResult(false, "unsupported data sink kind")
        };

    private async ValueTask<DataSinkTransportResult> SendMqttAsync(DataSinkDispatchRequest request, CancellationToken cancellationToken)
    {
        var configuration = request.Configuration.Deserialize<MqttSinkConfiguration>(JsonOptions) ?? throw new InvalidOperationException("MQTT configuration is missing.");
        var gate = _mqttLocks.GetOrAdd(request.SubscriptionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var client = _mqttClients.GetOrAdd(request.SubscriptionId, _ => new MqttClientFactory().CreateMqttClient());
            if (!client.IsConnected)
            {
                var builder = new MqttClientOptionsBuilder()
                    .WithClientId(configuration.ClientId ?? $"iot-platform-sink-{request.SubscriptionId:N}")
                    .WithTcpServer(configuration.Host, configuration.Port)
                    .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V500)
                    .WithCleanSession();
                if (!string.IsNullOrWhiteSpace(configuration.Username)) builder.WithCredentials(configuration.Username, configuration.Password);
                if (configuration.Tls) builder.WithTlsOptions(options => options.UseTls());
                await client.ConnectAsync(builder.Build(), cancellationToken);
            }
            var topic = configuration.Topic
                .Replace("{eventType}", request.EventType, StringComparison.Ordinal)
                .Replace("{subscriptionId}", request.SubscriptionId.ToString("N"), StringComparison.Ordinal);
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(request.Payload.GetRawText())
                .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)configuration.Qos)
                .WithRetainFlag(configuration.Retain)
                .Build();
            var result = await client.PublishAsync(message, cancellationToken);
            return result.IsSuccess
                ? new DataSinkTransportResult(true)
                : new DataSinkTransportResult(false, $"MQTT publish failed: {result.ReasonCode}");
        }
        catch
        {
            if (_mqttClients.TryRemove(request.SubscriptionId, out var failed)) failed.Dispose();
            throw;
        }
        finally { gate.Release(); }
    }

    private async ValueTask<DataSinkTransportResult> SendRedisAsync(DataSinkDispatchRequest request, CancellationToken cancellationToken)
    {
        var configuration = request.Configuration.Deserialize<RedisSinkConfiguration>(JsonOptions) ?? throw new InvalidOperationException("Redis configuration is missing.");
        var lazy = _redisConnections.GetOrAdd(request.SubscriptionId, _ => new Lazy<Task<ConnectionMultiplexer>>(
            () => ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions
            {
                AbortOnConnectFail = false,
                Ssl = configuration.Tls,
                User = configuration.Username,
                Password = configuration.Password,
                ConnectTimeout = 5_000,
                AsyncTimeout = 5_000,
                EndPoints = { { configuration.Host, configuration.Port } }
            }), LazyThreadSafetyMode.ExecutionAndPublication));
        ConnectionMultiplexer connection;
        try { connection = await lazy.Value.WaitAsync(cancellationToken); }
        catch { _redisConnections.TryRemove(request.SubscriptionId, out _); throw; }
        var body = request.Payload.GetRawText();
        if (configuration.Mode == "pubsub")
        {
            await connection.GetSubscriber().PublishAsync(RedisChannel.Literal(configuration.Channel), body);
        }
        else
        {
            await connection.GetDatabase(configuration.Database).StreamAddAsync(configuration.Channel,
            [
                new NameValueEntry("deliveryId", request.DeliveryId.ToString("N")),
                new NameValueEntry("eventType", request.EventType),
                new NameValueEntry("payload", body)
            ]);
        }
        return new DataSinkTransportResult(true);
    }

    private static async ValueTask<DataSinkTransportResult> SendPostgreSqlAsync(DataSinkDispatchRequest request, CancellationToken cancellationToken)
    {
        var configuration = request.Configuration.Deserialize<PostgreSqlSinkConfiguration>(JsonOptions) ?? throw new InvalidOperationException("PostgreSQL configuration is missing.");
        var root = request.Payload;
        var eventId = root.TryGetProperty("id", out var id) ? id.ToString() : request.DeliveryId.ToString("N");
        var tenantId = root.TryGetProperty("tenantId", out var tenant) && tenant.TryGetGuid(out var parsedTenant) ? parsedTenant : Guid.Empty;
        var occurredAt = root.TryGetProperty("occurredAt", out var occurred) && occurred.TryGetDateTimeOffset(out var parsedOccurred) ? parsedOccurred : DateTimeOffset.UtcNow;
        var sql = $"INSERT INTO \"{configuration.Schema}\".\"{configuration.Table}\" (delivery_id,event_id,tenant_id,event_type,occurred_at,payload) VALUES ($1,$2,$3,$4,$5,$6::jsonb) ON CONFLICT (delivery_id) DO NOTHING;";
        await using var connection = new NpgsqlConnection(configuration.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.AddWithValue(request.DeliveryId);
        command.Parameters.AddWithValue(eventId);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(request.EventType);
        command.Parameters.AddWithValue(occurredAt);
        command.Parameters.AddWithValue(request.Payload.GetRawText());
        await command.ExecuteNonQueryAsync(cancellationToken);
        return new DataSinkTransportResult(true);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _mqttClients.Values) client.Dispose();
        foreach (var lazy in _redisConnections.Values)
        {
            if (!lazy.IsValueCreated) continue;
            try { (await lazy.Value).Dispose(); } catch { }
        }
        foreach (var gate in _mqttLocks.Values) gate.Dispose();
    }
}

internal sealed class DataSinkDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    IDataSinkTransport transport,
    ILogger<DataSinkDispatcherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<DataSinkService>().DispatchDueAsync(transport, 100, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                PlatformObservability.RecordWorkerFailure("data-sink");
                logger.LogError(exception, "Data sink delivery cycle failed.");
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}
