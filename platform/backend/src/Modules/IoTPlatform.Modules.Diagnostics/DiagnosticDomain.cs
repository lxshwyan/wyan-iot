using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Diagnostics;

public enum DeviceDiagnosticSessionStatus
{
    Running = 1,
    Stopped = 2,
    CapacityReached = 3,
}

public enum DeviceDiagnosticOperationKind
{
    Poll = 1,
    Push = 2,
    Command = 3,
    Readback = 4,
}

public sealed record DiagnosticFrame(
    string Encoding,
    string Content,
    int OriginalBytes,
    bool Truncated,
    string Sha256);

public sealed record DeviceDiagnosticSession(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    string CreatedBy,
    DeviceDiagnosticSessionStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset PurgeAt,
    DateTimeOffset? EndedAt,
    int MaxEntries,
    int EntryCount)
{
    public bool IsCapturing(DateTimeOffset now) =>
        Status == DeviceDiagnosticSessionStatus.Running && ExpiresAt > now && EntryCount < MaxEntries;

    public string EffectiveStatus(DateTimeOffset now) =>
        Status == DeviceDiagnosticSessionStatus.Running && ExpiresAt <= now ? "Expired" : Status.ToString();

    public static DeviceDiagnosticSession Create(
        Guid id,
        Guid tenantId,
        Guid deviceId,
        string createdBy,
        int durationSeconds,
        int maxEntries,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || deviceId == Guid.Empty)
            throw new DomainRuleException("diagnostics.identifier_required", "诊断会话、租户和设备标识不能为空。");
        var actor = (createdBy ?? string.Empty).Trim();
        if (actor.Length is < 1 or > 200)
            throw new DomainRuleException("diagnostics.actor_invalid", "诊断发起人标识长度必须在 1 到 200 之间。");
        if (durationSeconds is < 30 or > 900)
            throw new DomainRuleException("diagnostics.duration_invalid", "诊断时长必须在 30 秒到 15 分钟之间。");
        if (maxEntries is < 10 or > 500)
            throw new DomainRuleException("diagnostics.capacity_invalid", "单次诊断最多记录 10 到 500 条 Trace。");

        var expiresAt = now.AddSeconds(durationSeconds);
        return new DeviceDiagnosticSession(
            id, tenantId, deviceId, actor, DeviceDiagnosticSessionStatus.Running,
            now, expiresAt, expiresAt.AddHours(24), null, maxEntries, 0);
    }
}

public sealed record DeviceDiagnosticTrace(
    Guid Id,
    Guid SessionId,
    Guid TenantId,
    Guid DeviceId,
    long Sequence,
    DeviceDiagnosticOperationKind OperationKind,
    string? CorrelationId,
    IReadOnlyList<string> PointIds,
    DiagnosticFrame? RequestFrame,
    DiagnosticFrame? ResponseFrame,
    string? DecodedPayload,
    string? TransformedPayload,
    double DurationMilliseconds,
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset CapturedAt);

public sealed record DeviceDiagnosticCapture(
    Guid Id,
    Guid TenantId,
    Guid DeviceId,
    DeviceDiagnosticOperationKind OperationKind,
    string? CorrelationId,
    IReadOnlyList<string> PointIds,
    DiagnosticFrame? RequestFrame,
    DiagnosticFrame? ResponseFrame,
    string? DecodedPayload,
    string? TransformedPayload,
    double DurationMilliseconds,
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset CapturedAt);

public enum DiagnosticAppendOutcome
{
    NoActiveSession,
    Appended,
    CapacityReached,
}

public static partial class DiagnosticSanitizer
{
    public const int MaxFrameBytes = 4096;
    public const int MaxPayloadCharacters = 16_384;

    public static DiagnosticFrame? FormatFrame(byte[]? value)
    {
        if (value is null || value.Length == 0) return null;
        var length = Math.Min(value.Length, MaxFrameBytes);
        var span = value.AsSpan(0, length);
        var printable = IsPrintable(span);
        var content = printable
            ? Redact(Encoding.UTF8.GetString(span))
            : Convert.ToHexString(span);
        return new DiagnosticFrame(
            printable ? "utf8" : "hex",
            content,
            value.Length,
            value.Length > length,
            Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant());
    }

    public static string? FormatPayload(object? value)
    {
        if (value is null) return null;
        var text = value is string stringValue ? stringValue : JsonSerializer.Serialize(value);
        text = Redact(text);
        return text.Length <= MaxPayloadCharacters
            ? text
            : text[..MaxPayloadCharacters] + "…[TRUNCATED]";
    }

    public static string? SafeText(string? value, int maxLength = 500)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var redacted = Redact(value.Trim());
        return redacted[..Math.Min(redacted.Length, maxLength)];
    }

    private static string Redact(string value)
    {
        try
        {
            using var json = JsonDocument.Parse(value);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream)) WriteRedacted(writer, json.RootElement);
            value = Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException) { }
        var result = JsonSecretPattern().Replace(value, "$1[REDACTED]$3");
        result = HeaderSecretPattern().Replace(result, "$1[REDACTED]");
        result = UriUserInfoPattern().Replace(result, "$1[REDACTED]@");
        return result;
    }

    private static void WriteRedacted(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject())
            {
                writer.WritePropertyName(property.Name);
                var name = property.Name.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
                if (!name.EndsWith("env", StringComparison.Ordinal) && (name.EndsWith("password", StringComparison.Ordinal)
                    || name.EndsWith("passwd", StringComparison.Ordinal) || name.EndsWith("secret", StringComparison.Ordinal)
                    || name.EndsWith("token", StringComparison.Ordinal) || name.EndsWith("apikey", StringComparison.Ordinal)
                    || name.EndsWith("privatekey", StringComparison.Ordinal) || name is "community" or "authorization"))
                    writer.WriteStringValue("[REDACTED]");
                else WriteRedacted(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        { writer.WriteStartArray(); foreach (var item in value.EnumerateArray()) WriteRedacted(writer, item); writer.WriteEndArray(); }
        else if (value.ValueKind == JsonValueKind.String) writer.WriteStringValue(UriUserInfoPattern().Replace(value.GetString()!, "$1[REDACTED]@"));
        else value.WriteTo(writer);
    }

    private static bool IsPrintable(ReadOnlySpan<byte> value)
    {
        foreach (var item in value)
        {
            if (item is not (9 or 10 or 13) && item is not (>= 32 and <= 126)) return false;
        }
        return true;
    }

    [GeneratedRegex("(?i)(\\\"?(?:password|passwd|secret|token|community|authorization|api[-_]?key)\\\"?\\s*[:=]\\s*\\\"?)([^\\\",;\\s}]+)(\\\"?)", RegexOptions.CultureInvariant)]
    private static partial Regex JsonSecretPattern();

    [GeneratedRegex("(?i)((?:authorization|proxy-authorization)\\s*:\\s*)[^\\r\\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderSecretPattern();

    [GeneratedRegex("(https?://)[^/@\\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UriUserInfoPattern();
}
