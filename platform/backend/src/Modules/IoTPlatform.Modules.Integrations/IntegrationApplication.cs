using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Integrations;

public sealed class IntegrationAuthenticationException(string code, string message) : Exception(message)
{
    public string ErrorCode { get; } = code;
}

public sealed class IntegrationAuthorizationException(string code, string message) : Exception(message)
{
    public string ErrorCode { get; } = code;
}

public interface IApiClientStore
{
    ValueTask AddAsync(ApiClient client, CancellationToken cancellationToken = default);
    ValueTask<ApiClient?> FindAsync(Guid clientId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<ApiClient>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask UpdateAsync(ApiClient client, CancellationToken cancellationToken = default);
}

public interface IApiAccessTokenStore
{
    ValueTask AddAsync(ApiAccessToken token, CancellationToken cancellationToken = default);
    ValueTask<ApiAccessToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default);
}

public interface IWebhookSubscriptionStore
{
    ValueTask AddAsync(WebhookSubscription subscription, CancellationToken cancellationToken = default);
    ValueTask<WebhookSubscription?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WebhookSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WebhookSubscription>> ListForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default);
}

public interface IWebhookDeliveryStore
{
    ValueTask AddAsync(WebhookDelivery delivery, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WebhookDelivery>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateAsync(WebhookDelivery delivery, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WebhookDelivery>> ListAsync(Guid tenantId, WebhookDeliveryStatus? status, int limit, CancellationToken cancellationToken = default);
}

public interface IDataSinkSubscriptionStore
{
    ValueTask AddAsync(DataSinkSubscription subscription, CancellationToken cancellationToken = default);
    ValueTask<DataSinkSubscription?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DataSinkSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DataSinkSubscription>> ListForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default);
}

public interface IDataSinkDeliveryStore
{
    ValueTask AddAsync(DataSinkDelivery delivery, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DataSinkDelivery>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateAsync(DataSinkDelivery delivery, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DataSinkDelivery>> ListAsync(Guid tenantId, DataSinkDeliveryStatus? status, int limit, CancellationToken cancellationToken = default);
}

public interface IIntegrationSecretProtector
{
    string Protect(string secret);
    string Unprotect(string protectedSecret);
}

public interface IWebhookTransport
{
    ValueTask<WebhookTransportResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default);
}

public sealed record WebhookRequest(Uri Endpoint, Guid DeliveryId, string EventType, string Timestamp, string Signature, string Body);
public sealed record WebhookTransportResult(bool Accepted, int StatusCode, string? Error);

public interface IDataSinkConfigurationValidator
{
    string ValidateAndNormalize(DataSinkKind kind, JsonElement configuration);
}

public interface IDataSinkTransport
{
    ValueTask<DataSinkTransportResult> SendAsync(DataSinkDispatchRequest request, CancellationToken cancellationToken = default);
}

public sealed record DataSinkDispatchRequest(
    Guid SubscriptionId,
    DataSinkKind Kind,
    JsonElement Configuration,
    Guid DeliveryId,
    string EventType,
    JsonElement Payload);

public sealed record DataSinkTransportResult(bool Accepted, string? Error = null);

public sealed class ApiClientService(IApiClientStore clients, IApiAccessTokenStore tokens, TimeProvider timeProvider)
{
    public async ValueTask<IssuedApiClient> CreateAsync(Guid tenantId, string name, IEnumerable<string> scopes, CancellationToken cancellationToken = default)
    {
        var issued = ApiClient.Issue(Guid.NewGuid(), tenantId, name, scopes, timeProvider.GetUtcNow());
        await clients.AddAsync(issued.Client, cancellationToken);
        return issued;
    }

    public ValueTask<IReadOnlyList<ApiClient>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) => clients.ListAsync(tenantId, cancellationToken);

    public async ValueTask RevokeAsync(Guid tenantId, Guid clientId, CancellationToken cancellationToken = default)
    {
        var client = await clients.FindAsync(clientId, cancellationToken);
        if (client is null || client.TenantId != tenantId) throw new DomainRuleException("integration.client_not_found", "API client was not found.");
        await clients.UpdateAsync(client.Revoke(timeProvider.GetUtcNow()), cancellationToken);
    }

    public async ValueTask<IssuedApiAccessToken> IssueTokenAsync(Guid clientId, string secret, IEnumerable<string> requestedScopes, CancellationToken cancellationToken = default)
    {
        var client = await clients.FindAsync(clientId, cancellationToken);
        if (client is null || !client.Verify(secret)) throw new IntegrationAuthenticationException("integration.client_authentication_failed", "API client credentials are invalid.");
        var requested = requestedScopes.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        var scopes = requested.Length == 0 ? client.Scopes : ApiClient.NormalizeScopes(requested);
        if (!scopes.IsSubsetOf(client.Scopes)) throw new IntegrationAuthorizationException("integration.scope_denied", "Requested scope exceeds the API client grant.");
        var plainText = ApiClient.CreateSecret("iota_");
        var now = timeProvider.GetUtcNow();
        var token = new ApiAccessToken(Guid.NewGuid(), client.Id, client.TenantId, ApiClient.Hash(plainText), scopes, now, now.AddHours(1), null);
        await tokens.AddAsync(token, cancellationToken);
        return new IssuedApiAccessToken(token, plainText);
    }

    public async ValueTask<ApiAccessToken> AuthenticateAsync(string plainText, string requiredScope, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(plainText)) throw new IntegrationAuthenticationException("integration.token_required", "Bearer access token is required.");
        var token = await tokens.FindByHashAsync(ApiClient.Hash(plainText), cancellationToken);
        if (token is null || !token.IsActive(timeProvider.GetUtcNow())) throw new IntegrationAuthenticationException("integration.token_invalid", "Bearer access token is invalid or expired.");
        var client = await clients.FindAsync(token.ClientId, cancellationToken);
        if (client?.Status != ApiClientStatus.Active) throw new IntegrationAuthenticationException("integration.client_revoked", "API client has been revoked.");
        if (!token.HasScope(requiredScope)) throw new IntegrationAuthorizationException("integration.scope_denied", "Bearer token does not contain the required scope.");
        return token;
    }
}

public sealed class WebhookService(
    IWebhookSubscriptionStore subscriptions,
    IWebhookDeliveryStore deliveries,
    IIntegrationSecretProtector protector,
    TimeProvider timeProvider)
{
    public async ValueTask<(WebhookSubscription Subscription, string SigningSecret)> CreateAsync(
        Guid tenantId, string name, Uri endpoint, IEnumerable<string> eventTypes, CancellationToken cancellationToken = default)
    {
        var secret = ApiClient.CreateSecret("ioth_");
        var subscription = WebhookSubscription.Create(Guid.NewGuid(), tenantId, name, endpoint, eventTypes, protector.Protect(secret), timeProvider.GetUtcNow());
        await subscriptions.AddAsync(subscription, cancellationToken);
        return (subscription, secret);
    }

    public ValueTask<IReadOnlyList<WebhookSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) => subscriptions.ListAsync(tenantId, cancellationToken);
    public ValueTask<IReadOnlyList<WebhookDelivery>> ListDeliveriesAsync(Guid tenantId, WebhookDeliveryStatus? status, int limit, CancellationToken cancellationToken = default) => deliveries.ListAsync(tenantId, status, Math.Clamp(limit, 1, 1000), cancellationToken);

    public async ValueTask<int> EnqueueAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        var targets = await subscriptions.ListForEventAsync(integrationEvent.TenantId, integrationEvent.Type, cancellationToken);
        var payload = integrationEvent.ToPayload();
        foreach (var subscription in targets)
            await deliveries.AddAsync(WebhookDelivery.Create(subscription.Id, integrationEvent.TenantId, integrationEvent.Id, integrationEvent.Type, integrationEvent.CorrelationId, payload, timeProvider.GetUtcNow()), cancellationToken);
        return targets.Count;
    }

    public async ValueTask<int> DispatchDueAsync(IWebhookTransport transport, int limit = 100, CancellationToken cancellationToken = default)
    {
        var due = await deliveries.ListDueAsync(timeProvider.GetUtcNow(), Math.Clamp(limit, 1, 1000), cancellationToken);
        var processed = 0;
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (delivery, token) =>
        {
            var subscription = await subscriptions.FindAsync(delivery.TenantId, delivery.SubscriptionId, token);
            WebhookDelivery updated;
            if (subscription is null || subscription.Status != WebhookStatus.Active)
            {
                updated = delivery.Fail("subscription is unavailable", timeProvider.GetUtcNow(), 1);
            }
            else
            {
                var body = delivery.Payload.GetRawText();
                var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var secret = protector.Unprotect(subscription.ProtectedSigningSecret);
                var signature = Sign(secret, timestamp + "." + body);
                try
                {
                    var result = await transport.SendAsync(new WebhookRequest(subscription.Endpoint, delivery.Id, delivery.EventType, timestamp, signature, body), token);
                    updated = result.Accepted ? delivery.Succeed(timeProvider.GetUtcNow()) : delivery.Fail(result.Error ?? $"HTTP {result.StatusCode}", timeProvider.GetUtcNow(), 10);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    updated = delivery.Fail(exception.Message, timeProvider.GetUtcNow(), 10);
                }
            }
            await deliveries.TryUpdateAsync(updated, delivery.Revision, token);
            Interlocked.Increment(ref processed);
        });
        return processed;
    }

    private static string Sign(string secret, string content)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return "sha256=" + Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
    }
}

public sealed class DataSinkService(
    IDataSinkSubscriptionStore subscriptions,
    IDataSinkDeliveryStore deliveries,
    IIntegrationSecretProtector protector,
    IDataSinkConfigurationValidator configurationValidator,
    TimeProvider timeProvider)
{
    public async ValueTask<DataSinkSubscription> CreateAsync(
        Guid tenantId,
        string name,
        DataSinkKind kind,
        IEnumerable<string> eventTypes,
        JsonElement configuration,
        CancellationToken cancellationToken = default)
    {
        var normalized = configurationValidator.ValidateAndNormalize(kind, configuration);
        var subscription = DataSinkSubscription.Create(
            Guid.NewGuid(), tenantId, name, kind, eventTypes,
            protector.Protect(normalized), timeProvider.GetUtcNow());
        await subscriptions.AddAsync(subscription, cancellationToken);
        return subscription;
    }

    public ValueTask<IReadOnlyList<DataSinkSubscription>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => subscriptions.ListAsync(tenantId, cancellationToken);

    public ValueTask<IReadOnlyList<DataSinkDelivery>> ListDeliveriesAsync(
        Guid tenantId,
        DataSinkDeliveryStatus? status,
        int limit,
        CancellationToken cancellationToken = default) =>
        deliveries.ListAsync(tenantId, status, Math.Clamp(limit, 1, 1_000), cancellationToken);

    public async ValueTask<int> EnqueueAsync(
        IntegrationEvent integrationEvent,
        CancellationToken cancellationToken = default)
    {
        var targets = await subscriptions.ListForEventAsync(
            integrationEvent.TenantId, integrationEvent.Type, cancellationToken);
        var payload = integrationEvent.ToPayload();
        foreach (var subscription in targets)
        {
            await deliveries.AddAsync(DataSinkDelivery.Create(
                subscription.Id,
                integrationEvent.TenantId,
                integrationEvent.Id,
                integrationEvent.Type,
                integrationEvent.CorrelationId,
                payload,
                timeProvider.GetUtcNow()), cancellationToken);
        }
        return targets.Count;
    }

    public async ValueTask<int> DispatchDueAsync(
        IDataSinkTransport transport,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var due = await deliveries.ListDueAsync(
            timeProvider.GetUtcNow(), Math.Clamp(limit, 1, 1_000), cancellationToken);
        var processed = 0;
        await Parallel.ForEachAsync(
            due,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (delivery, token) =>
            {
                var subscription = await subscriptions.FindAsync(delivery.TenantId, delivery.SubscriptionId, token);
                DataSinkDelivery updated;
                if (subscription is null || subscription.Status != DataSinkStatus.Active)
                {
                    updated = delivery.Fail("subscription is unavailable", timeProvider.GetUtcNow(), 1);
                }
                else
                {
                    try
                    {
                        using var document = JsonDocument.Parse(protector.Unprotect(subscription.ProtectedConfiguration));
                        var result = await transport.SendAsync(new DataSinkDispatchRequest(
                            subscription.Id,
                            subscription.Kind,
                            document.RootElement.Clone(),
                            delivery.Id,
                            delivery.EventType,
                            delivery.Payload), token);
                        updated = result.Accepted
                            ? delivery.Succeed(timeProvider.GetUtcNow())
                            : delivery.Fail(result.Error ?? "data sink rejected the event", timeProvider.GetUtcNow(), 10);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                    {
                        updated = delivery.Fail(exception.Message, timeProvider.GetUtcNow(), 10);
                    }
                }
                await deliveries.TryUpdateAsync(updated, delivery.Revision, token);
                Interlocked.Increment(ref processed);
            });
        return processed;
    }
}
