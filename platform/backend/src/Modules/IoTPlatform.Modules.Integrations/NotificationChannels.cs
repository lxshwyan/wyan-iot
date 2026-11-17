using System.Text.Json;

namespace IoTPlatform.Modules.Integrations;

public sealed record NotificationChannel(string Name, string Provider, bool Enabled, JsonElement Settings,
    string ProtectedSecrets, string OwnerSubject, IReadOnlyList<string> AlarmEvents, IReadOnlyList<Guid> RuleIds, bool HasCredentials = false);
public sealed record NotificationAttempt(int Number, DateTimeOffset At, string Status, string Detail, string? Receipt = null);
public sealed record NotificationDelivery(Guid ChannelId, string ChannelName, string Provider, string Title, string Message,
    string OwnerSubject, string Source, Guid? SourceId, DateTimeOffset CreatedAt,
    IReadOnlyList<NotificationAttempt> Attempts, string? Receipt = null, IReadOnlyList<string>? Targets = null, DateTimeOffset? ExpiresAt = null);
public sealed record NotificationSendResult(bool Accepted, string Detail, string? Receipt = null, bool Retryable = true, string? Outcome = null);

public interface INotificationTransport
{
    ValueTask<NotificationSendResult> SendAsync(Guid deliveryId, NotificationChannel channel, JsonElement secrets,
        NotificationDelivery delivery, CancellationToken cancellationToken = default);
}
