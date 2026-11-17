using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Integrations;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;
using MimeKit;

namespace IoTPlatform.WebApi;

internal sealed class NotificationService(IPlatformDocumentStore store, IIntegrationSecretProtector protector,
    BackgroundActorResolver actors, TenantAccessService access, INotificationTransport transport,
    IConfiguration configuration, TimeProvider time)
{
    internal const string Channels = "notification-channel";
    internal const string Deliveries = "notification-delivery";

    public async ValueTask<PlatformDocument> SaveAsync(Guid tenantId, Guid id, long expectedRevision, string name, string provider,
        bool enabled, JsonElement settings, JsonElement? secrets, IReadOnlyList<string> alarmEvents, IReadOnlyList<Guid> ruleIds,
        string subject, CancellationToken ct)
    {
        var existing = await store.FindAsync(tenantId, Channels, id, ct);
        if ((existing?.Revision ?? 0) != expectedRevision) throw Conflict();
        if (existing is not null && existing.Read<NotificationChannel>().Provider != provider)
            throw new DomainRuleException("notification.provider_immutable", "已有渠道不能更换服务商，请新建渠道。");
        if (secrets is { } supplied && supplied.ValueKind != JsonValueKind.Object) throw new DomainRuleException("notification.secret_invalid", "凭据必须是字段对象。");
        var savedSecrets = existing?.Read<NotificationChannel>().ProtectedSecrets;
        var secretValues = savedSecrets is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(protector.Unprotect(savedSecrets))!;
        if (secrets is { ValueKind: JsonValueKind.Object } input)
            foreach (var field in input.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.String || field.Value.GetString()!.Length > 8000)
                    throw new DomainRuleException("notification.secret_invalid", "渠道密钥格式无效。");
                if (!string.IsNullOrEmpty(field.Value.GetString())) secretValues[field.Name] = field.Value.GetString()!;
            }
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || settings.ValueKind != JsonValueKind.Object
            || settings.GetRawText().Length > 16000 || secretValues.Count > 8
            || alarmEvents.Any(e => e is not ("Active" or "Acknowledged" or "Recovered" or "Closed")))
            throw new DomainRuleException("notification.channel_invalid", "渠道名称、配置或告警订阅无效。");
        ValidateSettings(provider, settings, secretValues);
        var channel = new NotificationChannel(name.Trim(), provider, enabled, settings.Clone(),
            protector.Protect(JsonSerializer.Serialize(secretValues)), subject, alarmEvents.Distinct().ToArray(), ruleIds.Distinct().ToArray(), secretValues.Count > 0);
        var result = new PlatformDocument(id, tenantId, Channels, channel.Name, enabled ? "Enabled" : "Disabled", null,
            DocumentData.Write(channel), expectedRevision + 1, time.GetUtcNow());
        if (!await store.TrySaveAsync(result, expectedRevision, ct)) throw Conflict();
        return result;
    }

    internal void ValidateSettings(string provider, JsonElement settings, IReadOnlyDictionary<string, string> secrets)
    {
        var allowed = provider switch
        {
            "Smtp" => new[] { "host", "port", "security", "username", "from", "recipients" },
            "TencentSms" => ["appId", "signName", "templateId", "region", "phoneNumbers", "templateParameters"],
            "Webhook" => ["url"],
            _ => []
        };
        if (settings.EnumerateObject().Any(field => !allowed.Contains(field.Name, StringComparer.Ordinal)))
            throw new DomainRuleException("notification.settings_invalid", "渠道含有未知配置；密码和令牌必须填写到凭据字段。");
        string Required(string key) => settings.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()! : throw new DomainRuleException("notification.setting_required", $"请填写渠道配置：{key}。");
        void Secret(string key) { if (!secrets.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)) throw new DomainRuleException("notification.secret_required", $"请填写渠道凭据：{key}。"); }
        if (provider == "Smtp")
        {
            var host = Required("host");
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('/')) throw new DomainRuleException("notification.smtp_host_invalid", "邮件服务器地址无效。");
            if (!settings.TryGetProperty("port", out var port) || !port.TryGetInt32(out var number) || number is < 1 or > 65535)
                throw new DomainRuleException("notification.smtp_port_invalid", "邮件端口无效。");
            var security = Required("security");
            if (security is not ("StartTls" or "SslOnConnect") && !(security == "None" && configuration.GetValue("Notifications:AllowInsecureSmtp", false)))
                throw new DomainRuleException("notification.tls_required", "邮件必须使用STARTTLS或SSL连接。");
            if (!MailboxAddress.TryParse(Required("from"), out _)) throw new DomainRuleException("notification.address_invalid", "发件地址无效。");
            var recipients = Required("recipients").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (recipients.Length is < 1 or > 50 || recipients.Any(recipient => !MailboxAddress.TryParse(recipient, out _)))
                throw new DomainRuleException("notification.address_invalid", "请填写最多50个有效收件地址。");
            if (settings.TryGetProperty("username", out var user) && !string.IsNullOrWhiteSpace(user.GetString())) Secret("password");
        }
        else if (provider is "WeCom" or "DingTalk") Secret("token");
        else if (provider == "Webhook")
        {
            if (!Uri.TryCreate(Required("url"), UriKind.Absolute, out var url) || !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query)
                || !string.IsNullOrEmpty(url.Fragment) || url.Scheme != "https" && !(url.Scheme == "http" && configuration.GetValue("Notifications:AllowPrivateNetwork", false)))
                throw new DomainRuleException("notification.url_invalid", "Webhook需使用无密钥参数的HTTPS地址，鉴权令牌请填入凭据。");
        }
        else if (provider == "TencentSms")
        {
            _ = Required("appId"); _ = Required("signName"); _ = Required("templateId"); _ = Required("region");
            var numbers = Required("phoneNumbers").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (numbers.Length is < 1 or > 50 || numbers.Any(n => n.Length is < 8 or > 20 || !n.StartsWith('+') || !n[1..].All(char.IsAsciiDigit)))
                throw new DomainRuleException("notification.phone_invalid", "手机号需为+国家码格式，最多50个。");
            Secret("secretId"); Secret("secretKey");
        }
        else throw new DomainRuleException("notification.provider_invalid", "请选择有效通知渠道。");
    }

    public static object PublicChannel(PlatformDocument row)
    {
        var channel = row.Read<NotificationChannel>();
        return new
        {
            row.Id,
            row.TenantId,
            channel.Name,
            channel.Provider,
            channel.Enabled,
            channel.Settings,
            hasCredentials = channel.HasCredentials,
            channel.AlarmEvents,
            channel.RuleIds,
            row.Revision,
            row.UpdatedAt
        };
    }

    public async ValueTask<PlatformDocument> EnqueueAsync(Guid tenantId, Guid channelId, string title, string message, string owner,
        string source, Guid? sourceId, string idempotencyKey, CancellationToken ct, DateTimeOffset? expiresAt = null)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200 || message.Length > 4000)
            throw new DomainRuleException("notification.message_invalid", "通知标题或内容长度无效。");
        var channelRow = await store.FindAsync(tenantId, Channels, channelId, ct) ?? throw new ResourceNotFoundException("notification.channel_not_found", "通知渠道不存在。");
        var channel = channelRow.Read<NotificationChannel>();
        if (!channel.Enabled) throw new DomainRuleException("notification.channel_disabled", "通知渠道已停用。");
        var id = DocumentData.StableId($"notify:{tenantId}:{channelId}:{idempotencyKey}");
        var existing = await store.FindAsync(tenantId, Deliveries, id, ct);
        if (existing is not null) return existing;
        var now = time.GetUtcNow();
        var delivery = new NotificationDelivery(channelId, channel.Name, channel.Provider, title, message, owner, source, sourceId, now, [], ExpiresAt: expiresAt ?? now.AddDays(1));
        var row = new PlatformDocument(id, tenantId, Deliveries, title, "Pending", now, DocumentData.Write(delivery), 1, now, channelId);
        if (!await store.TrySaveAsync(row, 0, ct)) return (await store.FindAsync(tenantId, Deliveries, id, ct))!;
        return row;
    }

    public async ValueTask<PlatformDocument> RetryAsync(Guid tenantId, Guid id, long expectedRevision, ActorPrincipal actor, CancellationToken ct)
    {
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.IntegrationsManage, Deliveries, id, ct);
        var row = await store.FindAsync(tenantId, Deliveries, id, ct) ?? throw new ResourceNotFoundException("notification.delivery_not_found", "投递记录不存在。");
        if (row.State is not ("Failed" or "Unknown" or "PartiallyAccepted" or "Expired"))
            throw new DomainRuleException("notification.retry_invalid", "当前投递无需重试。");
        var data = row.Read<NotificationDelivery>();
        await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.IntegrationsManage, Channels, data.ChannelId, ct);
        if (data.Provider == "TencentSms" && data.Receipt is { Length: > 0 } receipt)
        {
            using var statuses = JsonDocument.Parse(receipt);
            var targets = statuses.RootElement.EnumerateArray().Where(item => item.GetProperty("code").GetString() != "Ok")
                .Select(item => item.GetProperty("phoneNumber").GetString()!).Distinct().ToArray();
            if (targets.Length == 0) throw new DomainRuleException("notification.targets_already_accepted", "这些号码已被服务商受理，不重复发送。");
            data = data with { Targets = targets };
        }
        data = data with { OwnerSubject = actor.SubjectId, ExpiresAt = time.GetUtcNow().AddDays(1) };
        var next = row with { State = "Pending", DueAt = time.GetUtcNow(), Data = DocumentData.Write(data), Revision = expectedRevision + 1, UpdatedAt = time.GetUtcNow() };
        if (!await store.TrySaveAsync(next, expectedRevision, ct)) throw Conflict();
        return next;
    }

    public async ValueTask ObserveAlarmAsync(Alarm alarm, AlarmLifecycleChange change, CancellationToken ct)
    {
        for (var page = 1; ; page++)
        {
            var channels = await store.QueryAsync(alarm.TenantId, Channels, new(page, 100), ct);
            foreach (var row in channels.Items)
            {
                var channel = row.Read<NotificationChannel>();
                if (!channel.Enabled || !channel.AlarmEvents.Contains(change.ToString()) || channel.RuleIds.Count > 0 && !channel.RuleIds.Contains(alarm.RuleId)) continue;
                await EnqueueAsync(alarm.TenantId, row.Id, $"设备告警 · {alarm.AlarmType}", $"{change}\n{alarm.Message}", channel.OwnerSubject,
                    "Alarm", alarm.Id, $"alarm:{alarm.Id}:{change}:{alarm.OccurrenceCount}", ct);
            }
            if (page * 100 >= channels.Total) break;
        }
    }

    public async ValueTask ProcessDueAsync(CancellationToken ct)
    {
        var due = await store.QueryAsync(null, Deliveries, new(1, 100, DueBefore: time.GetUtcNow()), ct);
        await Parallel.ForEachAsync(due.Items, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(configuration.GetValue("Notifications:MaxConcurrentDeliveries", 4), 1, 16), CancellationToken = ct }, async (candidate, token) =>
        {
            var now = time.GetUtcNow();
            var data = candidate.Read<NotificationDelivery>();
            if (candidate.State == "Sending")
            {
                var interrupted = data with { Attempts = [.. data.Attempts, new(data.Attempts.Count + 1, now, "Unknown", "发送进程中断，服务商结果未知；请核对后手动重试。")] };
                await store.TrySaveAsync(candidate with { State = "Unknown", DueAt = null, Data = DocumentData.Write(interrupted), Revision = candidate.Revision + 1, UpdatedAt = now }, candidate.Revision, ct);
                return;
            }
            if (data.ExpiresAt is { } expires && now >= expires)
            {
                await store.TrySaveAsync(candidate with { State = "Expired", DueAt = null, Revision = candidate.Revision + 1, UpdatedAt = now }, candidate.Revision, ct);
                return;
            }
            var claimed = candidate with { State = "Sending", DueAt = now.AddMinutes(2), Revision = candidate.Revision + 1, UpdatedAt = now };
            if (!await store.TrySaveAsync(claimed, candidate.Revision, ct)) return;
            NotificationSendResult result;
            try
            {
                var row = await store.FindAsync(candidate.TenantId, Channels, data.ChannelId, ct) ?? throw new ResourceNotFoundException("notification.channel_not_found", "通知渠道已删除。");
                var channel = row.Read<NotificationChannel>();
                await access.EnsureAuthorizedAsync(actors.Resolve(channel.OwnerSubject), candidate.TenantId, PlatformActions.IntegrationsManage, Channels, row.Id, ct);
                await access.EnsureAuthorizedAsync(actors.Resolve(data.OwnerSubject), candidate.TenantId, PlatformActions.IntegrationsManage, Channels, row.Id, ct);
                if (!channel.Enabled) result = new(false, "渠道已停用。", Retryable: false);
                else
                {
                    using var secret = JsonDocument.Parse(protector.Unprotect(channel.ProtectedSecrets));
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    result = await transport.SendAsync(candidate.Id, channel, secret.RootElement, data, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (AccessDeniedException) { result = new(false, "渠道创建者已无发送权限。", Retryable: false); }
            catch (ResourceNotFoundException) { result = new(false, "通知渠道已删除。", Retryable: false); }
            catch (MailKit.Security.AuthenticationException) { result = new(false, "通知服务商拒绝认证，请更新渠道凭据。", Retryable: false); }
            catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            { result = new(false, "连接中断或服务商响应无法确认；请核对发送记录后手动重试。", Retryable: false, Outcome: "Unknown"); }
            catch (Exception) { result = new(false, "渠道配置或凭据无效，请检查配置后重试。", Retryable: false); }
            var attempt = new NotificationAttempt((data.Attempts.LastOrDefault()?.Number ?? 0) + 1, now, result.Outcome ?? (result.Accepted ? "ProviderAccepted" : "Failed"), result.Detail, result.Receipt);
            data = data with { Attempts = [.. data.Attempts.TakeLast(19), attempt], Receipt = result.Receipt };
            var retry = !result.Accepted && result.Retryable && attempt.Number < 5;
            await store.TrySaveAsync(claimed with
            {
                State = result.Outcome ?? (result.Accepted ? "ProviderAccepted" : retry ? "Retrying" : "Failed"),
                DueAt = retry ? now.AddSeconds(Math.Min(3600, 15 * Math.Pow(2, attempt.Number))) : null,
                Data = DocumentData.Write(data),
                Revision = claimed.Revision + 1,
                UpdatedAt = time.GetUtcNow()
            }, claimed.Revision, ct);
        });
    }

    internal static DomainRuleException Conflict() => new("notification.revision_conflict", "渠道或投递记录已改变，请刷新重试。");
}
