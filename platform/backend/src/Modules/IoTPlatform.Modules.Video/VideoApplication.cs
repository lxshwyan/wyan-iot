using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Video;

public sealed record MediaNodeDescriptor(
    string Id,
    string Name,
    Uri ManagementBaseUri,
    Uri PlaybackBaseUri,
    Uri PublicHlsBaseUri,
    Uri PublicWebRtcBaseUri,
    Uri PublicPlaybackBaseUri,
    string ApiToken,
    bool Enabled,
    IReadOnlySet<string> Capabilities);

public sealed record MediaNodeHealth(bool Online, string? Version, string? Error);

public sealed record MediaPathConfiguration(
    string StreamPath,
    string SourceUri,
    bool RecordingEnabled);

public sealed record MediaRecordingSpan(DateTimeOffset StartedAt, decimal DurationSeconds);

public sealed record MediaAuthorizationRequest(
    string? Token,
    string? Action,
    string? Path,
    string? Protocol,
    string? Query);

public sealed record IssuedVideoPlaybackGrant(
    VideoPlaybackGrant Grant,
    string Token,
    Uri PlaybackUri);

public interface IVideoStore
{
    ValueTask<IReadOnlyList<VideoResource>> ListResourcesAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<VideoResource?> FindResourceAsync(Guid tenantId, Guid resourceId, CancellationToken cancellationToken = default);
    ValueTask AddResourceAsync(VideoResource resource, CancellationToken cancellationToken = default);
    ValueTask UpdateResourceAsync(VideoResource resource, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<VideoChannel>> ListChannelsAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<VideoChannel?> FindChannelAsync(Guid tenantId, Guid channelId, CancellationToken cancellationToken = default);
    ValueTask AddChannelAsync(VideoChannel channel, CancellationToken cancellationToken = default);
    ValueTask UpdateChannelAsync(VideoChannel channel, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<VideoRecording>> ListRecordingsAsync(Guid tenantId, Guid channelId, CancellationToken cancellationToken = default);
    ValueTask UpsertRecordingsAsync(IReadOnlyList<VideoRecording> recordings, CancellationToken cancellationToken = default);
    ValueTask AddGrantAsync(VideoPlaybackGrant grant, CancellationToken cancellationToken = default);
    ValueTask<VideoPlaybackGrant?> FindGrantAsync(Guid tenantId, Guid grantId, CancellationToken cancellationToken = default);
    ValueTask<VideoPlaybackGrant?> FindGrantByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);
    ValueTask UpdateGrantAsync(VideoPlaybackGrant grant, CancellationToken cancellationToken = default);
    ValueTask PurgeExpiredGrantsAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);
}

public interface IVideoSecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedValue);
}

public interface IMediaNodeCatalog
{
    IReadOnlyList<MediaNodeDescriptor> List();
    MediaNodeDescriptor GetRequired(string nodeId);
    MediaNodeDescriptor SelectRequired(params string[] capabilities);
    bool VerifyApiToken(string token);
}

public interface IMediaNodeClient
{
    ValueTask<MediaNodeHealth> CheckAsync(MediaNodeDescriptor node, CancellationToken cancellationToken = default);
    ValueTask ProvisionAsync(MediaNodeDescriptor node, MediaPathConfiguration path, CancellationToken cancellationToken = default);
    ValueTask RemoveAsync(MediaNodeDescriptor node, string streamPath, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<MediaRecordingSpan>> ListRecordingsAsync(
        MediaNodeDescriptor node,
        string streamPath,
        CancellationToken cancellationToken = default);
}

public sealed class VideoService(
    IVideoStore store,
    IVideoSecretProtector secrets,
    IMediaNodeCatalog nodes,
    IMediaNodeClient media,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public ValueTask<IReadOnlyList<VideoResource>> ListResourcesAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListResourcesAsync(tenantId, cancellationToken);

    public ValueTask<IReadOnlyList<VideoChannel>> ListChannelsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListChannelsAsync(tenantId, cancellationToken);

    public ValueTask<IReadOnlyList<VideoRecording>> ListRecordingsAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default) => store.ListRecordingsAsync(tenantId, channelId, cancellationToken);

    public async ValueTask<VideoResource> CreateResourceAsync(
        Guid tenantId,
        string name,
        VideoResourceKind kind,
        Guid? deviceId,
        Guid? assetNodeId,
        string? vendor,
        string? model,
        string? serialNumber,
        CancellationToken cancellationToken = default)
    {
        var resource = VideoResource.Create(
            ids.NewGuid(), tenantId, name, kind, deviceId, assetNodeId,
            vendor, model, serialNumber, timeProvider.GetUtcNow());
        await store.AddResourceAsync(resource, cancellationToken);
        return resource;
    }

    public async ValueTask<VideoChannel> CreateChannelAsync(
        Guid tenantId,
        Guid resourceId,
        string name,
        string channelCode,
        string sourceUri,
        bool recordingEnabled,
        CancellationToken cancellationToken = default)
    {
        var resource = await store.FindResourceAsync(tenantId, resourceId, cancellationToken)
            ?? throw new ResourceNotFoundException("video.resource_not_found", "视频资源不存在。");
        if (resource.Status != VideoResourceStatus.Active)
            throw new DomainRuleException("video.resource_disabled", "已停用的视频资源不能新增通道。");

        var source = ValidateSourceUri(sourceUri);
        var node = nodes.SelectRequired("rtsp-pull", "hls", "webrtc");
        var now = timeProvider.GetUtcNow();
        var channel = VideoChannel.Create(
            ids.NewGuid(), tenantId, resourceId, name, channelCode, node.Id,
            secrets.Protect(source.AbsoluteUri), SanitizeSource(source), recordingEnabled, now);
        await store.AddChannelAsync(channel, cancellationToken);
        return await SynchronizeStoredChannelAsync(channel, cancellationToken);
    }

    public async ValueTask<VideoChannel> SynchronizeChannelAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default)
    {
        var channel = await store.FindChannelAsync(tenantId, channelId, cancellationToken)
            ?? throw new ResourceNotFoundException("video.channel_not_found", "视频通道不存在。");
        if (channel.Status == VideoChannelStatus.Disabled)
            throw new DomainRuleException("video.channel_disabled", "已停用的视频通道不能重新同步。");
        return await SynchronizeStoredChannelAsync(channel, cancellationToken);
    }

    public async ValueTask<VideoChannel> DisableChannelAsync(
        Guid tenantId,
        Guid channelId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var channel = await store.FindChannelAsync(tenantId, channelId, cancellationToken)
            ?? throw new ResourceNotFoundException("video.channel_not_found", "视频通道不存在。");
        if (channel.Revision != expectedRevision)
            throw new DomainRuleException("video.channel_revision_conflict", "视频通道已被其他操作修改，请刷新后重试。");

        string? warning = null;
        try
        {
            await media.RemoveAsync(nodes.GetRequired(channel.MediaNodeId), channel.StreamPath, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            warning = $"核心已停用通道，但媒体节点清理失败：{exception.Message}";
        }

        var disabled = channel.Disable(timeProvider.GetUtcNow(), warning);
        await store.UpdateChannelAsync(disabled, expectedRevision, cancellationToken);
        return disabled;
    }

    public async ValueTask<IReadOnlyList<VideoRecording>> SynchronizeRecordingsAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default)
    {
        var channel = await GetReadyChannelAsync(tenantId, channelId, cancellationToken);
        if (!channel.RecordingEnabled)
            throw new DomainRuleException("video.recording_disabled", "该通道未启用录像。");
        var node = nodes.GetRequired(channel.MediaNodeId);
        IReadOnlyList<MediaRecordingSpan> spans;
        try
        {
            spans = await media.ListRecordingsAsync(node, channel.StreamPath, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DomainRuleException(
                "video.recording_sync_failed",
                $"录像索引同步失败，请检查媒体节点回放服务：{exception.Message}");
        }
        var now = timeProvider.GetUtcNow();
        var existing = await store.ListRecordingsAsync(tenantId, channelId, cancellationToken);
        var byStart = existing.ToDictionary(item => item.StartedAt);
        var recordings = spans
            .Where(span => span.DurationSeconds > 0)
            .Select(span => byStart.GetValueOrDefault(span.StartedAt)
                ?? VideoRecording.Create(ids.NewGuid(), tenantId, channelId, span.StartedAt, span.DurationSeconds, now))
            .ToArray();
        await store.UpsertRecordingsAsync(recordings, cancellationToken);
        return await store.ListRecordingsAsync(tenantId, channelId, cancellationToken);
    }

    public async ValueTask<IssuedVideoPlaybackGrant> IssuePlaybackGrantAsync(
        Guid tenantId,
        Guid channelId,
        Guid? recordingId,
        VideoPlaybackProtocol protocol,
        string subjectId,
        int lifetimeSeconds = 120,
        CancellationToken cancellationToken = default)
    {
        if (lifetimeSeconds is < 30 or > 900)
            throw new DomainRuleException("video.grant_lifetime_invalid", "播放授权有效期必须在 30 秒到 15 分钟之间。");
        var channel = await GetReadyChannelAsync(tenantId, channelId, cancellationToken);
        var node = nodes.GetRequired(channel.MediaNodeId);
        var health = await media.CheckAsync(node, cancellationToken);
        if (!health.Online)
            throw new DomainRuleException("video.media_node_unavailable", health.Error ?? "媒体节点当前不可用。");

        VideoRecording? recording = null;
        if (protocol == VideoPlaybackProtocol.Recording)
        {
            if (recordingId is null)
                throw new DomainRuleException("video.recording_required", "录像播放必须选择一段录像。");
            recording = (await store.ListRecordingsAsync(tenantId, channelId, cancellationToken))
                .SingleOrDefault(item => item.Id == recordingId)
                ?? throw new ResourceNotFoundException("video.recording_not_found", "录像索引不存在。");
        }
        else if (recordingId is not null)
        {
            throw new DomainRuleException("video.recording_not_allowed", "实时播放不能绑定录像。");
        }

        var token = CreateToken();
        var now = timeProvider.GetUtcNow();
        var grant = VideoPlaybackGrant.Create(
            ids.NewGuid(), tenantId, channelId, recordingId, subjectId, protocol,
            HashToken(token), now, now.AddSeconds(lifetimeSeconds));
        await store.AddGrantAsync(grant, cancellationToken);
        return new IssuedVideoPlaybackGrant(grant, token, BuildPlaybackUri(node, channel, recording, protocol, token));
    }

    public async ValueTask RevokeGrantAsync(
        Guid tenantId,
        Guid grantId,
        CancellationToken cancellationToken = default)
    {
        var grant = await store.FindGrantAsync(tenantId, grantId, cancellationToken)
            ?? throw new ResourceNotFoundException("video.grant_not_found", "播放授权不存在。");
        await store.UpdateGrantAsync(grant.Revoke(timeProvider.GetUtcNow()), cancellationToken);
    }

    public async ValueTask<bool> AuthorizeMediaAsync(
        MediaAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        var token = request.Token?.Trim();
        if (string.IsNullOrWhiteSpace(token)) token = ReadQueryValue(request.Query, "grant");
        if (string.IsNullOrWhiteSpace(token) || token.Length > 500) return false;

        var action = request.Action?.Trim().ToLowerInvariant() ?? string.Empty;
        if ((action is "api" or "metrics" or "pprof" or "playback") && nodes.VerifyApiToken(token))
            return true;
        if (action is not ("read" or "playback")) return false;

        var grant = await store.FindGrantByTokenHashAsync(HashToken(token), cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (grant is null || !grant.IsActive(now)) return false;
        var channel = await store.FindChannelAsync(grant.TenantId, grant.ChannelId, cancellationToken);
        if (channel is null || channel.Status != VideoChannelStatus.Ready) return false;

        var requestedPath = request.Path?.Trim();
        if (string.IsNullOrEmpty(requestedPath)) requestedPath = ReadQueryValue(request.Query, "path");
        if (!string.Equals(requestedPath, channel.StreamPath, StringComparison.Ordinal)) return false;

        return grant.Protocol switch
        {
            VideoPlaybackProtocol.Hls => action == "read"
                && string.Equals(request.Protocol, "hls", StringComparison.OrdinalIgnoreCase),
            VideoPlaybackProtocol.WebRtc => action == "read"
                && string.Equals(request.Protocol, "webrtc", StringComparison.OrdinalIgnoreCase),
            VideoPlaybackProtocol.Recording => action == "playback",
            _ => false,
        };
    }

    public ValueTask PurgeExpiredGrantsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default) => store.PurgeExpiredGrantsAsync(olderThan, cancellationToken);

    private async ValueTask<VideoChannel> SynchronizeStoredChannelAsync(
        VideoChannel channel,
        CancellationToken cancellationToken)
    {
        var expectedRevision = channel.Revision;
        VideoChannel updated;
        try
        {
            var node = nodes.GetRequired(channel.MediaNodeId);
            var health = await media.CheckAsync(node, cancellationToken);
            if (!health.Online)
                throw new DomainRuleException("video.media_node_unavailable", health.Error ?? "媒体节点当前不可用。");
            await media.ProvisionAsync(
                node,
                new MediaPathConfiguration(
                    channel.StreamPath,
                    secrets.Unprotect(channel.ProtectedSourceUri),
                    channel.RecordingEnabled),
                cancellationToken);
            updated = channel.MarkReady(timeProvider.GetUtcNow());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            updated = channel.MarkFailed(exception.Message, timeProvider.GetUtcNow());
        }
        await store.UpdateChannelAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    private async ValueTask<VideoChannel> GetReadyChannelAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken)
    {
        var channel = await store.FindChannelAsync(tenantId, channelId, cancellationToken)
            ?? throw new ResourceNotFoundException("video.channel_not_found", "视频通道不存在。");
        if (channel.Status != VideoChannelStatus.Ready)
            throw new DomainRuleException("video.channel_not_ready", "视频通道尚未同步到可用媒体节点。");
        return channel;
    }

    private static Uri ValidateSourceUri(string value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
            || uri.Host.Length == 0
            || (uri.Scheme != "rtsp" && uri.Scheme != "rtsps")
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new DomainRuleException("video.source_uri_invalid", "当前视频源必须是有效的 RTSP 或 RTSPS 地址。");
        }
        if (uri.AbsoluteUri.Length > 2_000)
            throw new DomainRuleException("video.source_uri_too_long", "视频源地址不能超过 2000 个字符。");
        return uri;
    }

    private static string SanitizeSource(Uri source)
    {
        var builder = new UriBuilder(source) { UserName = string.Empty, Password = string.Empty, Query = string.Empty };
        return builder.Uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
    }

    private static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return "vpg_" + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static Uri BuildPlaybackUri(
        MediaNodeDescriptor node,
        VideoChannel channel,
        VideoRecording? recording,
        VideoPlaybackProtocol protocol,
        string token)
    {
        if (protocol == VideoPlaybackProtocol.Hls)
            return new Uri(node.PublicHlsBaseUri, $"{channel.StreamPath}/index.m3u8");
        if (protocol == VideoPlaybackProtocol.WebRtc)
            return new Uri(node.PublicWebRtcBaseUri, $"{channel.StreamPath}/whep");

        var item = recording ?? throw new InvalidOperationException("Recording playback requires an index item.");
        var path = Uri.EscapeDataString(channel.StreamPath);
        var start = Uri.EscapeDataString(item.StartedAt.ToString("O", CultureInfo.InvariantCulture));
        var duration = item.DurationSeconds.ToString(CultureInfo.InvariantCulture);
        var grant = Uri.EscapeDataString(token);
        return new Uri(node.PublicPlaybackBaseUri, $"get?path={path}&start={start}&duration={duration}&format=mp4&grant={grant}");
    }

    private static string? ReadQueryValue(string? query, string key)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var name = separator < 0 ? pair : pair[..separator];
            if (!string.Equals(Uri.UnescapeDataString(name), key, StringComparison.Ordinal)) continue;
            return separator < 0 ? string.Empty : Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
        }
        return null;
    }
}
