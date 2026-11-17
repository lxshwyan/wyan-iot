using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Modules.Integrations;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class IntegrationTests
{
    [Fact]
    public async Task Client_credentials_are_scoped_revocable_and_webhooks_are_idempotent_and_signed()
    {
        var clients = new InMemoryApiClientStore();
        var tokens = new InMemoryApiAccessTokenStore();
        var service = new ApiClientService(clients, tokens, TimeProvider.System);
        var tenantId = Guid.NewGuid();
        var issuedClient = await service.CreateAsync(tenantId, "BMS connector", [IntegrationScopes.TelemetryRead, IntegrationScopes.CommandsExecute]);
        var issuedToken = await service.IssueTokenAsync(issuedClient.Client.Id, issuedClient.Secret, [IntegrationScopes.TelemetryRead]);

        Assert.Equal(tenantId, (await service.AuthenticateAsync(issuedToken.PlainText, IntegrationScopes.TelemetryRead)).TenantId);
        await Assert.ThrowsAsync<IntegrationAuthorizationException>(async () => await service.AuthenticateAsync(issuedToken.PlainText, IntegrationScopes.CommandsExecute));
        await service.RevokeAsync(tenantId, issuedClient.Client.Id);
        await Assert.ThrowsAsync<IntegrationAuthenticationException>(async () => await service.AuthenticateAsync(issuedToken.PlainText, IntegrationScopes.TelemetryRead));

        var subscriptions = new InMemoryWebhookSubscriptionStore();
        var deliveries = new InMemoryWebhookDeliveryStore();
        var webhooks = new WebhookService(subscriptions, deliveries, new PassthroughProtector(), TimeProvider.System);
        var created = await webhooks.CreateAsync(tenantId, "Operations", new Uri("https://hooks.example.test/iot"), ["telemetry.updated"]);
        var integrationEvent = new IntegrationEvent("message-001", "telemetry.updated", tenantId, "correlation-001", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(new { value = 42 }));
        await webhooks.EnqueueAsync(integrationEvent);
        await webhooks.EnqueueAsync(integrationEvent);
        Assert.Single(await webhooks.ListDeliveriesAsync(tenantId, null, 10));

        var transport = new RecordingTransport();
        Assert.Equal(1, await webhooks.DispatchDueAsync(transport));
        var request = Assert.Single(transport.Requests);
        Assert.StartsWith("sha256=", request.Signature, StringComparison.Ordinal);
        Assert.Equal(created.Subscription.Endpoint, request.Endpoint);
        Assert.Equal(WebhookDeliveryStatus.Delivered, Assert.Single(await webhooks.ListDeliveriesAsync(tenantId, null, 10)).Status);
    }

    [Fact]
    public async Task Webhook_outage_retries_with_backoff_and_reaches_dead_letter()
    {
        var time = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var deliveries = new InMemoryWebhookDeliveryStore();
        var webhooks = new WebhookService(new InMemoryWebhookSubscriptionStore(), deliveries, new PassthroughProtector(), time);
        var tenantId = Guid.NewGuid();
        await webhooks.CreateAsync(tenantId, "Unavailable", new Uri("https://hooks.example.test/iot"), ["telemetry.updated"]);
        await webhooks.EnqueueAsync(new IntegrationEvent("outage-001", "telemetry.updated", tenantId, "outage", time.GetUtcNow(), JsonSerializer.SerializeToElement(new { value = 1 })));

        for (var attempt = 0; attempt < 10; attempt++)
        {
            Assert.Equal(1, await webhooks.DispatchDueAsync(new FailedTransport()));
            time.Advance(TimeSpan.FromMinutes(6));
        }

        var delivery = Assert.Single(await webhooks.ListDeliveriesAsync(tenantId, null, 10));
        Assert.Equal(WebhookDeliveryStatus.DeadLetter, delivery.Status);
        Assert.Equal(10, delivery.AttemptCount);
    }

    [Fact]
    public async Task Data_sinks_share_durable_idempotent_delivery_and_hide_protected_configuration()
    {
        var tenantId = Guid.NewGuid();
        var subscriptions = new InMemoryDataSinkSubscriptionStore();
        var deliveries = new InMemoryDataSinkDeliveryStore();
        var service = new DataSinkService(
            subscriptions, deliveries, new PassthroughProtector(),
            new PassthroughConfigurationValidator(), TimeProvider.System);
        var configuration = JsonSerializer.SerializeToElement(new { host = "broker.example.test", topic = "iot/events/{eventType}" });
        var subscription = await service.CreateAsync(
            tenantId, "MQTT analytics", DataSinkKind.Mqtt,
            ["telemetry.updated", "device.event.received"], configuration);
        Assert.DoesNotContain("broker.example.test", subscription.ProtectedConfiguration, StringComparison.OrdinalIgnoreCase);

        var integrationEvent = new IntegrationEvent(
            "message-001", "telemetry.updated", tenantId, "correlation-001",
            DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(new { value = 42 }));
        await service.EnqueueAsync(integrationEvent);
        await service.EnqueueAsync(integrationEvent);
        Assert.Single(await service.ListDeliveriesAsync(tenantId, null, 10));

        var transport = new RecordingDataSinkTransport();
        Assert.Equal(1, await service.DispatchDueAsync(transport));
        var request = Assert.Single(transport.Requests);
        Assert.Equal(DataSinkKind.Mqtt, request.Kind);
        Assert.Equal("broker.example.test", request.Configuration.GetProperty("host").GetString());
        Assert.Equal(DataSinkDeliveryStatus.Delivered, Assert.Single(await service.ListDeliveriesAsync(tenantId, null, 10)).Status);
    }

    private sealed class PassthroughProtector : IIntegrationSecretProtector
    {
        public string Protect(string secret) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(secret));
        public string Unprotect(string protectedSecret) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedSecret));
    }

    private sealed class PassthroughConfigurationValidator : IDataSinkConfigurationValidator
    {
        public string ValidateAndNormalize(DataSinkKind kind, JsonElement configuration) => configuration.GetRawText();
    }

    private sealed class RecordingDataSinkTransport : IDataSinkTransport
    {
        public List<DataSinkDispatchRequest> Requests { get; } = [];
        public ValueTask<DataSinkTransportResult> SendAsync(DataSinkDispatchRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return ValueTask.FromResult(new DataSinkTransportResult(true));
        }
    }

    private sealed class RecordingTransport : IWebhookTransport
    {
        public List<WebhookRequest> Requests { get; } = [];
        public ValueTask<WebhookTransportResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return ValueTask.FromResult(new WebhookTransportResult(true, 204, null));
        }
    }

    private sealed class FailedTransport : IWebhookTransport
    {
        public ValueTask<WebhookTransportResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new WebhookTransportResult(false, 503, "downstream unavailable"));
    }

    private sealed class MutableTimeProvider(DateTimeOffset value) : TimeProvider
    {
        private DateTimeOffset _value = value;
        public override DateTimeOffset GetUtcNow() => _value;
        public void Advance(TimeSpan duration) => _value += duration;
    }
}
