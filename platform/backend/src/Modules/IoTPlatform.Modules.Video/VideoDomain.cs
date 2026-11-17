using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Video;

public enum VideoResourceKind
{
    Camera = 1,
    NetworkVideoRecorder = 2,
}

public enum VideoResourceStatus
{
    Active = 1,
    Disabled = 2,
}

public enum VideoChannelStatus
{
    Pending = 1,
    Ready = 2,
    Failed = 3,
    Disabled = 4,
}

public enum VideoPlaybackProtocol
{
    Hls = 1,
    WebRtc = 2,
    Recording = 3,
}

public sealed record VideoResource(
    Guid Id,
    Guid TenantId,
    string Name,
    VideoResourceKind Kind,
    Guid? DeviceId,
    Guid? AssetNodeId,
    string? Vendor,
    string? Model,
    string? SerialNumber,
    VideoResourceStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static VideoResource Create(
        Guid id,
        Guid tenantId,
        string name,
        VideoResourceKind kind,
        Guid? deviceId,
        Guid? assetNodeId,
        string? vendor,
        string? model,
        string? serialNumber,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new DomainRuleException("video.resource_identifier_required", "视频资源和租户标识不能为空。");
        if (!Enum.IsDefined(kind))
            throw new DomainRuleException("video.resource_kind_invalid", "视频资源类型无效。");

        return new VideoResource(
            id,
            tenantId,
            NormalizeRequired(name, 128, "video.resource_name_invalid", "视频资源名称"),
            kind,
            deviceId,
            assetNodeId,
            NormalizeOptional(vendor, 128, "video.resource_vendor_invalid", "厂商"),
            NormalizeOptional(model, 128, "video.resource_model_invalid", "型号"),
            NormalizeOptional(serialNumber, 128, "video.resource_serial_invalid", "序列号"),
            VideoResourceStatus.Active,
            now,
            now,
            1);
    }

    public VideoResource Disable(DateTimeOffset now) => Status == VideoResourceStatus.Disabled
        ? this
        : this with { Status = VideoResourceStatus.Disabled, UpdatedAt = now, Revision = Revision + 1 };

    private static string NormalizeRequired(string value, int maximum, string code, string label)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length is < 1 || normalized.Length > maximum)
            throw new DomainRuleException(code, $"{label}长度必须在 1 到 {maximum} 个字符之间。");
        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maximum, string code, string label)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized)) return null;
        if (normalized.Length > maximum)
            throw new DomainRuleException(code, $"{label}不能超过 {maximum} 个字符。");
        return normalized;
    }
}

public sealed record VideoChannel(
    Guid Id,
    Guid TenantId,
    Guid ResourceId,
    string Name,
    string ChannelCode,
    string MediaNodeId,
    string StreamPath,
    string ProtectedSourceUri,
    string SourceLabel,
    bool RecordingEnabled,
    VideoChannelStatus Status,
    string? LastError,
    DateTimeOffset? LastSynchronizedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static VideoChannel Create(
        Guid id,
        Guid tenantId,
        Guid resourceId,
        string name,
        string channelCode,
        string mediaNodeId,
        string protectedSourceUri,
        string sourceLabel,
        bool recordingEnabled,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || resourceId == Guid.Empty)
            throw new DomainRuleException("video.channel_identifier_required", "视频通道、资源和租户标识不能为空。");
        var normalizedCode = NormalizeCode(channelCode);
        var normalizedNode = NormalizeIdentifier(mediaNodeId, "video.media_node_invalid", "媒体节点");
        if (string.IsNullOrWhiteSpace(protectedSourceUri))
            throw new DomainRuleException("video.source_required", "视频源地址不能为空。");

        return new VideoChannel(
            id,
            tenantId,
            resourceId,
            NormalizeName(name),
            normalizedCode,
            normalizedNode,
            $"t_{tenantId:N}_c_{id:N}",
            protectedSourceUri,
            NormalizeSourceLabel(sourceLabel),
            recordingEnabled,
            VideoChannelStatus.Pending,
            null,
            null,
            now,
            now,
            1);
    }

    public VideoChannel MarkReady(DateTimeOffset now) => this with
    {
        Status = VideoChannelStatus.Ready,
        LastError = null,
        LastSynchronizedAt = now,
        UpdatedAt = now,
        Revision = Revision + 1,
    };

    public VideoChannel MarkFailed(string error, DateTimeOffset now) => this with
    {
        Status = VideoChannelStatus.Failed,
        LastError = NormalizeError(error),
        LastSynchronizedAt = now,
        UpdatedAt = now,
        Revision = Revision + 1,
    };

    public VideoChannel Disable(DateTimeOffset now, string? warning = null) => this with
    {
        Status = VideoChannelStatus.Disabled,
        LastError = string.IsNullOrWhiteSpace(warning) ? null : NormalizeError(warning),
        UpdatedAt = now,
        Revision = Revision + 1,
    };

    private static string NormalizeName(string value)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > 128)
            throw new DomainRuleException("video.channel_name_invalid", "通道名称长度必须在 1 到 128 个字符之间。");
        return normalized;
    }

    private static string NormalizeCode(string value)
    {
        var normalized = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length is < 1 or > 64 || normalized.Any(character =>
            !(char.IsLetterOrDigit(character) || character is '.' or '_' or '-')))
        {
            throw new DomainRuleException("video.channel_code_invalid", "通道编码只能包含字母、数字、点、下划线和短横线，长度为 1 到 64。");
        }
        return normalized;
    }

    private static string NormalizeIdentifier(string value, string code, string label)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > 128)
            throw new DomainRuleException(code, $"{label}标识长度必须在 1 到 128 个字符之间。");
        return normalized;
    }

    private static string NormalizeSourceLabel(string value)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > 300)
            throw new DomainRuleException("video.source_label_invalid", "视频源摘要长度必须在 1 到 300 个字符之间。");
        return normalized;
    }

    private static string NormalizeError(string value)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length == 0) normalized = "媒体节点同步失败。";
        return normalized.Length <= 500 ? normalized : normalized[..500];
    }
}

public sealed record VideoRecording(
    Guid Id,
    Guid TenantId,
    Guid ChannelId,
    DateTimeOffset StartedAt,
    decimal DurationSeconds,
    DateTimeOffset IndexedAt)
{
    public DateTimeOffset EndedAt => StartedAt.AddSeconds((double)DurationSeconds);

    public static VideoRecording Create(
        Guid id,
        Guid tenantId,
        Guid channelId,
        DateTimeOffset startedAt,
        decimal durationSeconds,
        DateTimeOffset indexedAt)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || channelId == Guid.Empty)
            throw new DomainRuleException("video.recording_identifier_required", "录像、通道和租户标识不能为空。");
        if (durationSeconds is <= 0 or > 86_400)
            throw new DomainRuleException("video.recording_duration_invalid", "单段录像时长必须大于 0 且不超过 24 小时。");
        return new VideoRecording(id, tenantId, channelId, startedAt, decimal.Round(durationSeconds, 3), indexedAt);
    }
}

public sealed record VideoPlaybackGrant(
    Guid Id,
    Guid TenantId,
    Guid ChannelId,
    Guid? RecordingId,
    string SubjectId,
    VideoPlaybackProtocol Protocol,
    string TokenHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt)
{
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;

    public static VideoPlaybackGrant Create(
        Guid id,
        Guid tenantId,
        Guid channelId,
        Guid? recordingId,
        string subjectId,
        VideoPlaybackProtocol protocol,
        string tokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || channelId == Guid.Empty)
            throw new DomainRuleException("video.grant_identifier_required", "播放授权、通道和租户标识不能为空。");
        if (!Enum.IsDefined(protocol))
            throw new DomainRuleException("video.protocol_invalid", "播放协议无效。");
        if ((protocol == VideoPlaybackProtocol.Recording) != (recordingId is not null))
            throw new DomainRuleException("video.recording_grant_invalid", "录像播放授权必须且只能绑定录像。");
        var normalizedSubject = (subjectId ?? string.Empty).Trim();
        if (normalizedSubject.Length is < 1 or > 200)
            throw new DomainRuleException("video.grant_subject_invalid", "播放授权主体无效。");
        if (tokenHash.Length != 64)
            throw new DomainRuleException("video.grant_token_invalid", "播放授权令牌摘要无效。");
        if (expiresAt <= now || expiresAt > now.AddMinutes(15))
            throw new DomainRuleException("video.grant_expiry_invalid", "播放授权有效期必须大于 0 且不超过 15 分钟。");
        return new VideoPlaybackGrant(
            id, tenantId, channelId, recordingId, normalizedSubject, protocol,
            tokenHash, now, expiresAt, null);
    }

    public VideoPlaybackGrant Revoke(DateTimeOffset now) => RevokedAt is null ? this with { RevokedAt = now } : this;
}
