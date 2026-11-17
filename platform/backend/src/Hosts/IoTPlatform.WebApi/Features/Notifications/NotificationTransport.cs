using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.Modules.Integrations;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace IoTPlatform.WebApi;

internal sealed class NotificationTransport(IHttpClientFactory clients, IConfiguration configuration, TimeProvider time) : INotificationTransport
{
    public async ValueTask<NotificationSendResult> SendAsync(Guid deliveryId, NotificationChannel channel, JsonElement secrets,
        NotificationDelivery delivery, CancellationToken cancellationToken = default)
    {
        var settings = channel.Settings;
        string Setting(string key, string fallback = "") => settings.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : fallback;
        string Secret(string key) => secrets.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (channel.Provider == "Smtp")
        {
            var host = Setting("host"); var port = settings.GetProperty("port").GetInt32();
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
            if (addresses.Length == 0 || !configuration.GetValue("Notifications:AllowPrivateNetwork", false) && addresses.Any(HttpWebhookTransport.IsForbidden))
                return new(false, "邮件服务器地址不在允许的网络范围。", Retryable: false);
            using var client = new SmtpClient { Timeout = 25000 };
            Socket? socket = null;
            foreach (var address in addresses)
            {
                var next = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try { await next.ConnectAsync(new IPEndPoint(address, port), cancellationToken); socket = next; break; }
                catch (Exception e) when (e is SocketException or IOException) { next.Dispose(); }
            }
            if (socket is null) return new(false, "无法连接邮件服务器。");
            using (socket)
            {
                var security = Enum.Parse<SecureSocketOptions>(Setting("security"));
                await client.ConnectAsync(socket, host, port, security, cancellationToken);
                if (!string.IsNullOrWhiteSpace(Setting("username"))) await client.AuthenticateAsync(Setting("username"), Secret("password"), cancellationToken);
                var message = new MimeMessage { Subject = delivery.Title, MessageId = $"{deliveryId:N}@wyan-iot.local" };
                message.From.Add(MailboxAddress.Parse(Setting("from")));
                foreach (var recipient in Setting("recipients").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    message.To.Add(MailboxAddress.Parse(recipient));
                message.Body = new TextPart("plain") { Text = delivery.Message };
                await client.SendAsync(message, cancellationToken);
                try { await client.DisconnectAsync(true, cancellationToken); }
                catch (Exception e) when (e is IOException or SmtpProtocolException or OperationCanceledException) { /* DATA already accepted; a failed QUIT must not resend. */ }
                return new(true, "SMTP服务器已受理；此状态不表示收件人已读或已进入收件箱。", message.MessageId);
            }
        }
        var text = delivery.Title + "\n" + delivery.Message;
        Uri endpoint; object body;
        if (channel.Provider == "WeCom")
        {
            endpoint = new("https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=" + Uri.EscapeDataString(Secret("token")));
            body = new { msgtype = "text", text = new { content = text } };
        }
        else if (channel.Provider == "DingTalk")
        {
            var url = "https://oapi.dingtalk.com/robot/send?access_token=" + Uri.EscapeDataString(Secret("token"));
            if (!string.IsNullOrWhiteSpace(Secret("signingSecret")))
            {
                var timestamp = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret("signingSecret")), Encoding.UTF8.GetBytes(timestamp + "\n" + Secret("signingSecret"))));
                url += "&timestamp=" + timestamp + "&sign=" + Uri.EscapeDataString(signature);
            }
            endpoint = new(url); body = new { msgtype = "text", text = new { content = text } };
        }
        else if (channel.Provider == "TencentSms")
        {
            var parameters = Setting("templateParameters", "{{title}}\n{{message}}").Split('\n').Select(p => p.Replace("{{title}}", delivery.Title, StringComparison.Ordinal).Replace("{{message}}", delivery.Message, StringComparison.Ordinal)).ToArray();
            body = new
            {
                PhoneNumberSet = delivery.Targets ?? Setting("phoneNumbers").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                SmsSdkAppId = Setting("appId"),
                SignName = Setting("signName"),
                TemplateId = Setting("templateId"),
                TemplateParamSet = parameters,
                SessionContext = deliveryId.ToString("N")
            };
            endpoint = new("https://sms.tencentcloudapi.com/");
        }
        else
        {
            endpoint = new(Setting("url")); body = new { id = deliveryId, title = delivery.Title, message = delivery.Message, source = delivery.Source, sourceId = delivery.SourceId };
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        var json = JsonSerializer.Serialize(body);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Add("X-Notification-Id", deliveryId.ToString());
        if (channel.Provider == "Webhook" && Secret("token") is { Length: > 0 } token)
            request.Headers.Authorization = new("Bearer", token);
        if (channel.Provider == "TencentSms")
        {
            var now = time.GetUtcNow();
            request.Headers.Add("X-TC-Action", "SendSms"); request.Headers.Add("X-TC-Version", "2021-01-11");
            request.Headers.Add("X-TC-Region", Setting("region")); request.Headers.Add("X-TC-Timestamp", now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("Authorization", TencentAuthorization(Secret("secretId"), Secret("secretKey"), json, now));
        }
        using var response = await clients.CreateClient("notifications").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return new(false, $"服务商返回HTTP {(int)response.StatusCode}。", Retryable: (int)response.StatusCode is 408 or 429 or >= 500);
        if (channel.Provider == "Webhook") return new(true, "Webhook接收端已受理。", deliveryId.ToString());
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var limited = new MemoryStream(); var buffer = new byte[4096];
        while (true)
        {
            var length = await stream.ReadAsync(buffer, cancellationToken); if (length == 0) break;
            if (limited.Length + length > 65536) return new(false, "服务商响应超出允许长度。", Retryable: false);
            limited.Write(buffer, 0, length);
        }
        using var result = JsonDocument.Parse(limited.ToArray());
        if (channel.Provider == "TencentSms")
        {
            var root = result.RootElement.GetProperty("Response");
            if (root.TryGetProperty("Error", out var error))
                return new(false, "短信服务商拒绝请求：" + SafeCode(error.GetProperty("Code").GetString()), Retryable: false);
            var statuses = root.GetProperty("SendStatusSet").EnumerateArray().ToArray();
            var expectedNumbers = (delivery.Targets ?? Setting("phoneNumbers").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
            var returnedNumbers = statuses.Select(item => item.GetProperty("PhoneNumber").GetString() ?? "").ToArray();
            if (returnedNumbers.Length != expectedNumbers.Count || returnedNumbers.Distinct().Count() != returnedNumbers.Length || !expectedNumbers.SetEquals(returnedNumbers))
                return new(false, "短信服务商返回的号码清单不完整，请核对服务商发送记录后处理。", Retryable: false, Outcome: "Unknown");
            var accepted = statuses.Length > 0 && statuses.All(item => item.GetProperty("Code").GetString() == "Ok");
            // Mixed results must not automatically resend to recipients already accepted.
            var anyAccepted = statuses.Any(item => item.GetProperty("Code").GetString() == "Ok");
            var receipt = JsonSerializer.Serialize(statuses.Select(item => new
            {
                phoneNumber = item.GetProperty("PhoneNumber").GetString(),
                code = SafeCode(item.GetProperty("Code").GetString()),
                serialNo = item.TryGetProperty("SerialNo", out var serial) ? SafeCode(serial.GetString()) : null
            }));
            return new(accepted, accepted ? "短信服务商已受理，最终送达以运营商回执为准。" : anyAccepted ? "部分号码已受理；重试只发送失败号码。" : "短信服务商未受理，请检查签名、模板与号码。", receipt, Retryable: false, Outcome: anyAccepted && !accepted ? "PartiallyAccepted" : null);
        }
        var code = result.RootElement.GetProperty("errcode").GetInt32();
        return code == 0 ? new(true, "企业消息服务商已受理。", deliveryId.ToString()) : new(false, $"企业消息服务商拒绝请求，错误码{code}。", Retryable: code is -1 or 45009);
    }

    internal static string TencentAuthorization(string secretId, string secretKey, string body, DateTimeOffset now)
    {
        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        static byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
        var date = now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var scope = date + "/sms/tc3_request";
        var canonical = "POST\n/\n\ncontent-type:application/json; charset=utf-8\nhost:sms.tencentcloudapi.com\n\ncontent-type;host\n" + Hash(body);
        var toSign = "TC3-HMAC-SHA256\n" + now.ToUnixTimeSeconds() + "\n" + scope + "\n" + Hash(canonical);
        var signing = Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("TC3" + secretKey), date), "sms"), "tc3_request");
        return $"TC3-HMAC-SHA256 Credential={secretId}/{scope}, SignedHeaders=content-type;host, Signature={Convert.ToHexString(Hmac(signing, toSign)).ToLowerInvariant()}";
    }

    private static string SafeCode(string? value) => value is { Length: <= 120 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' or '_') ? value : "Unknown";
}
