using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Integrations;

public static class IntegrationScopes
{
    public const string TelemetryRead = "telemetry.read";
    public const string CommandsExecute = "commands.execute";
    public const string WebhooksRead = "webhooks.read";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        TelemetryRead, CommandsExecute, WebhooksRead
    };
}

public enum ApiClientStatus { Active = 1, Revoked = 2 }

public sealed record ApiClient(
    Guid Id, Guid TenantId, string Name, string SecretHash, IReadOnlySet<string> Scopes,
    ApiClientStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt)
{
    public static IssuedApiClient Issue(Guid id, Guid tenantId, string name, IEnumerable<string> scopes, DateTimeOffset now)
    {
        var normalized = NormalizeScopes(scopes);
        if (id == Guid.Empty || tenantId == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128)
            throw new DomainRuleException("integration.client_invalid", "API client identifiers and name are required.");
        var secret = CreateSecret("iotc_");
        return new IssuedApiClient(new ApiClient(id, tenantId, name.Trim(), Hash(secret), normalized, ApiClientStatus.Active, now, null), secret);
    }

    public bool Verify(string secret) => Status == ApiClientStatus.Active && FixedEquals(SecretHash, Hash(secret));
    public ApiClient Revoke(DateTimeOffset now) => this with { Status = ApiClientStatus.Revoked, RevokedAt = now };

    internal static IReadOnlySet<string> NormalizeScopes(IEnumerable<string> scopes)
    {
        var result = scopes.Select(value => value.Trim()).Where(value => value.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (result.Count is < 1 or > 20 || result.Any(value => !IntegrationScopes.All.Contains(value)))
            throw new DomainRuleException("integration.scope_invalid", "One or more integration scopes are invalid.");
        return result;
    }

    internal static string CreateSecret(string prefix)
    {
        var value = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return prefix + value;
    }

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static bool FixedEquals(string left, string right) => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(left), Convert.FromHexString(right));
}

public sealed record IssuedApiClient(ApiClient Client, string Secret);

public sealed record ApiAccessToken(
    Guid Id, Guid ClientId, Guid TenantId, string TokenHash, IReadOnlySet<string> Scopes,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt)
{
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
    public bool HasScope(string scope) => Scopes.Contains(scope);
}

public sealed record IssuedApiAccessToken(ApiAccessToken Token, string PlainText);

public enum WebhookStatus { Active = 1, Disabled = 2 }

public sealed record WebhookSubscription(
    Guid Id, Guid TenantId, string Name, Uri Endpoint, IReadOnlySet<string> EventTypes,
    string ProtectedSigningSecret, WebhookStatus Status, DateTimeOffset CreatedAt)
{
    public static WebhookSubscription Create(
        Guid id, Guid tenantId, string name, Uri endpoint, IEnumerable<string> eventTypes,
        string protectedSigningSecret, DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128)
            throw new DomainRuleException("webhook.subscription_invalid", "Webhook identifiers and name are required.");
        EnsureSafeEndpoint(endpoint);
        var events = eventTypes.Select(value => value.Trim()).Where(value => value.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (events.Count is < 1 or > 32 || events.Any(value => value.Length > 128))
            throw new DomainRuleException("webhook.event_types_invalid", "Webhook event types are invalid.");
        return new WebhookSubscription(id, tenantId, name.Trim(), endpoint, events, protectedSigningSecret, WebhookStatus.Active, now);
    }

    private static void EnsureSafeEndpoint(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo) || endpoint.Port is < 1 or > 65535)
            throw new DomainRuleException("webhook.endpoint_invalid", "Webhook endpoint must be an absolute HTTPS URL without embedded credentials.");
        if (IPAddress.TryParse(endpoint.Host, out var address) && (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || IsPrivate(address)))
            throw new DomainRuleException("webhook.endpoint_forbidden", "Webhook endpoint cannot target loopback, link-local or private IP addresses.");
    }

    private static bool IsPrivate(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && (bytes[0] == 10 || bytes[0] == 127 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 169 && bytes[1] == 254));
    }
}

public enum WebhookDeliveryStatus { Pending = 1, Delivered = 2, DeadLetter = 3 }

public sealed record WebhookDelivery(
    Guid Id, Guid SubscriptionId, Guid TenantId, string EventType, string CorrelationId,
    JsonElement Payload, WebhookDeliveryStatus Status, int AttemptCount, DateTimeOffset CreatedAt,
    DateTimeOffset NextAttemptAt, DateTimeOffset? DeliveredAt, string? LastError, long Revision)
{
    public static WebhookDelivery Create(Guid subscriptionId, Guid tenantId, string eventId, string eventType, string correlationId, JsonElement payload, DateTimeOffset now)
    {
        var identity = SHA256.HashData(Encoding.UTF8.GetBytes($"{subscriptionId:N}:{eventId}"));
        return new WebhookDelivery(new Guid(identity.AsSpan(0, 16)), subscriptionId, tenantId, eventType, correlationId, payload.Clone(), WebhookDeliveryStatus.Pending, 0, now, now, null, null, 1);
    }

    public WebhookDelivery Succeed(DateTimeOffset now) => this with
    {
        Status = WebhookDeliveryStatus.Delivered,
        AttemptCount = AttemptCount + 1,
        DeliveredAt = now,
        LastError = null,
        Revision = Revision + 1
    };

    public WebhookDelivery Fail(string error, DateTimeOffset now, int maximumAttempts)
    {
        var attempts = AttemptCount + 1;
        return this with
        {
            Status = attempts >= maximumAttempts ? WebhookDeliveryStatus.DeadLetter : WebhookDeliveryStatus.Pending,
            AttemptCount = attempts,
            NextAttemptAt = now.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(attempts, 8)))),
            LastError = error.Length > 1000 ? error[..1000] : error,
            Revision = Revision + 1
        };
    }
}

public sealed record IntegrationEvent(string Id, string Type, Guid TenantId, string CorrelationId, DateTimeOffset OccurredAt, JsonElement Data)
{
    public JsonElement ToPayload() => JsonSerializer.SerializeToElement(new
    {
        specVersion = "1.0",
        id = Id,
        type = Type,
        tenantId = TenantId,
        correlationId = CorrelationId,
        occurredAt = OccurredAt,
        data = Data
    });
}

public enum DataSinkKind { Mqtt = 1, Redis = 2, PostgreSql = 3 }
public enum DataSinkStatus { Active = 1, Disabled = 2 }
public enum DataSinkDeliveryStatus { Pending = 1, Delivered = 2, DeadLetter = 3 }

public sealed record DataSinkSubscription(
    Guid Id,
    Guid TenantId,
    string Name,
    DataSinkKind Kind,
    IReadOnlySet<string> EventTypes,
    string ProtectedConfiguration,
    DataSinkStatus Status,
    DateTimeOffset CreatedAt)
{
    public static DataSinkSubscription Create(
        Guid id,
        Guid tenantId,
        string name,
        DataSinkKind kind,
        IEnumerable<string> eventTypes,
        string protectedConfiguration,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128)
            throw new DomainRuleException("data_sink.subscription_invalid", "数据目标标识和名称无效。");
        if (!Enum.IsDefined(kind))
            throw new DomainRuleException("data_sink.kind_invalid", "数据目标类型无效。");
        var events = eventTypes.Select(value => value.Trim()).Where(value => value.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (events.Count is < 1 or > 32 || events.Any(value => value.Length > 128))
            throw new DomainRuleException("data_sink.event_types_invalid", "数据目标事件类型无效。");
        if (string.IsNullOrWhiteSpace(protectedConfiguration) || protectedConfiguration.Length > 128 * 1024)
            throw new DomainRuleException("data_sink.configuration_invalid", "数据目标配置无效。");
        return new DataSinkSubscription(
            id,
            tenantId,
            name.Trim(),
            kind,
            events,
            protectedConfiguration,
            DataSinkStatus.Active,
            now);
    }
}

public sealed record DataSinkDelivery(
    Guid Id,
    Guid SubscriptionId,
    Guid TenantId,
    string EventType,
    string CorrelationId,
    JsonElement Payload,
    DataSinkDeliveryStatus Status,
    int AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? DeliveredAt,
    string? LastError,
    long Revision)
{
    public static DataSinkDelivery Create(
        Guid subscriptionId,
        Guid tenantId,
        string eventId,
        string eventType,
        string correlationId,
        JsonElement payload,
        DateTimeOffset now)
    {
        var identity = SHA256.HashData(Encoding.UTF8.GetBytes($"sink:{subscriptionId:N}:{eventId}"));
        return new DataSinkDelivery(
            new Guid(identity.AsSpan(0, 16)), subscriptionId, tenantId, eventType, correlationId,
            payload.Clone(), DataSinkDeliveryStatus.Pending, 0, now, now, null, null, 1);
    }

    public DataSinkDelivery Succeed(DateTimeOffset now) => this with
    {
        Status = DataSinkDeliveryStatus.Delivered,
        AttemptCount = AttemptCount + 1,
        DeliveredAt = now,
        LastError = null,
        Revision = Revision + 1
    };

    public DataSinkDelivery Fail(string error, DateTimeOffset now, int maximumAttempts)
    {
        var attempts = AttemptCount + 1;
        return this with
        {
            Status = attempts >= maximumAttempts ? DataSinkDeliveryStatus.DeadLetter : DataSinkDeliveryStatus.Pending,
            AttemptCount = attempts,
            NextAttemptAt = now.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(attempts, 8)))),
            LastError = error.Length > 1_000 ? error[..1_000] : error,
            Revision = Revision + 1
        };
    }
}
