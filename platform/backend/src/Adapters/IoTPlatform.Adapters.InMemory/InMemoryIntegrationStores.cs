using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Integrations;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryApiClientStore : IApiClientStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, ApiClient> _items = [];

    public ValueTask AddAsync(ApiClient client, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _items.Add(client.Id, client);
        return ValueTask.CompletedTask;
    }

    public ValueTask<ApiClient?> FindAsync(Guid clientId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.GetValueOrDefault(clientId));
    }

    public ValueTask<IReadOnlyList<ApiClient>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<ApiClient>>(_items.Values.Where(item => item.TenantId == tenantId).OrderBy(item => item.Name).ToArray());
    }

    public ValueTask UpdateAsync(ApiClient client, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_items.ContainsKey(client.Id)) throw new DomainRuleException("integration.client_not_found", "API client was not found.");
            _items[client.Id] = client;
        }
        return ValueTask.CompletedTask;
    }
}

public sealed class InMemoryApiAccessTokenStore : IApiAccessTokenStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ApiAccessToken> _items = new(StringComparer.Ordinal);
    public ValueTask AddAsync(ApiAccessToken token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _items.Add(token.TokenHash, token);
        return ValueTask.CompletedTask;
    }
    public ValueTask<ApiAccessToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.GetValueOrDefault(tokenHash));
    }
}

public sealed class InMemoryWebhookSubscriptionStore : IWebhookSubscriptionStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, WebhookSubscription> _items = [];
    public ValueTask AddAsync(WebhookSubscription subscription, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _items.Add(subscription.Id, subscription);
        return ValueTask.CompletedTask;
    }
    public ValueTask<WebhookSubscription?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var item = _items.GetValueOrDefault(id);
            return ValueTask.FromResult(item?.TenantId == tenantId ? item : null);
        }
    }
    public ValueTask<IReadOnlyList<WebhookSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<WebhookSubscription>>(_items.Values.Where(item => item.TenantId == tenantId).OrderBy(item => item.Name).ToArray());
    }
    public ValueTask<IReadOnlyList<WebhookSubscription>> ListForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<WebhookSubscription>>(_items.Values.Where(item => item.TenantId == tenantId && item.Status == WebhookStatus.Active && item.EventTypes.Contains(eventType)).ToArray());
    }
}

public sealed class InMemoryWebhookDeliveryStore : IWebhookDeliveryStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, WebhookDelivery> _items = [];
    public ValueTask AddAsync(WebhookDelivery delivery, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _items.TryAdd(delivery.Id, delivery);
        return ValueTask.CompletedTask;
    }
    public ValueTask<IReadOnlyList<WebhookDelivery>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var due = _items.Values.Where(item => item.Status == WebhookDeliveryStatus.Pending && item.NextAttemptAt <= now).OrderBy(item => item.NextAttemptAt).Take(limit).ToArray();
            foreach (var item in due) _items[item.Id] = item with { NextAttemptAt = now.AddMinutes(2) };
            return ValueTask.FromResult<IReadOnlyList<WebhookDelivery>>(due);
        }
    }
    public ValueTask<bool> TryUpdateAsync(WebhookDelivery delivery, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _items.GetValueOrDefault(delivery.Id);
            if (current is null || current.Revision != expectedRevision) return ValueTask.FromResult(false);
            _items[delivery.Id] = delivery;
            return ValueTask.FromResult(true);
        }
    }
    public ValueTask<IReadOnlyList<WebhookDelivery>> ListAsync(Guid tenantId, WebhookDeliveryStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<WebhookDelivery>>(_items.Values.Where(item => item.TenantId == tenantId && (status is null || item.Status == status)).OrderByDescending(item => item.CreatedAt).Take(Math.Clamp(limit, 1, 1000)).ToArray());
    }
}

public sealed class InMemoryDataSinkSubscriptionStore : IDataSinkSubscriptionStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DataSinkSubscription> _items = [];

    public ValueTask AddAsync(DataSinkSubscription subscription, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _items.Add(subscription.Id, subscription);
        return ValueTask.CompletedTask;
    }

    public ValueTask<DataSinkSubscription?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var item = _items.GetValueOrDefault(id);
            return ValueTask.FromResult(item?.TenantId == tenantId ? item : null);
        }
    }

    public ValueTask<IReadOnlyList<DataSinkSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<DataSinkSubscription>>(
            _items.Values.Where(item => item.TenantId == tenantId).OrderBy(item => item.Name).ToArray());
    }

    public ValueTask<IReadOnlyList<DataSinkSubscription>> ListForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<DataSinkSubscription>>(
            _items.Values.Where(item => item.TenantId == tenantId && item.Status == DataSinkStatus.Active && item.EventTypes.Contains(eventType)).ToArray());
    }
}

public sealed class InMemoryDataSinkDeliveryStore : IDataSinkDeliveryStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DataSinkDelivery> _items = [];

    public ValueTask AddAsync(DataSinkDelivery delivery, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _items.TryAdd(delivery.Id, delivery);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<DataSinkDelivery>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var due = _items.Values
                .Where(item => item.Status == DataSinkDeliveryStatus.Pending && item.NextAttemptAt <= now)
                .OrderBy(item => item.NextAttemptAt)
                .Take(limit)
                .ToArray();
            foreach (var item in due) _items[item.Id] = item with { NextAttemptAt = now.AddMinutes(2) };
            return ValueTask.FromResult<IReadOnlyList<DataSinkDelivery>>(due);
        }
    }

    public ValueTask<bool> TryUpdateAsync(DataSinkDelivery delivery, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _items.GetValueOrDefault(delivery.Id);
            if (current is null || current.Revision != expectedRevision) return ValueTask.FromResult(false);
            _items[delivery.Id] = delivery;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<IReadOnlyList<DataSinkDelivery>> ListAsync(Guid tenantId, DataSinkDeliveryStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<DataSinkDelivery>>(
            _items.Values
                .Where(item => item.TenantId == tenantId && (status is null || item.Status == status))
                .OrderByDescending(item => item.CreatedAt)
                .Take(Math.Clamp(limit, 1, 1_000))
                .ToArray());
    }
}
