using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Video;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryVideoStore : IVideoStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, VideoResource> _resources = [];
    private readonly Dictionary<Guid, VideoChannel> _channels = [];
    private readonly Dictionary<Guid, VideoRecording> _recordings = [];
    private readonly Dictionary<Guid, VideoPlaybackGrant> _grants = [];

    public ValueTask<IReadOnlyList<VideoResource>> ListResourcesAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<VideoResource>>(_resources.Values
                .Where(item => item.TenantId == tenantId)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray());
        }
    }

    public ValueTask<VideoResource?> FindResourceAsync(
        Guid tenantId,
        Guid resourceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _resources.GetValueOrDefault(resourceId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask AddResourceAsync(VideoResource resource, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_resources.Values.Any(item => item.TenantId == resource.TenantId
                && string.Equals(item.Name, resource.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DomainRuleException("video.resource_name_duplicate", "同一租户内的视频资源名称不能重复。");
            }
            _resources.Add(resource.Id, resource);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateResourceAsync(
        VideoResource resource,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _resources.GetValueOrDefault(resource.Id);
            if (current is null || current.TenantId != resource.TenantId)
                throw new DomainRuleException("video.resource_not_found", "视频资源不存在。");
            if (current.Revision != expectedRevision)
                throw new DomainRuleException("video.resource_revision_conflict", "视频资源已被其他操作修改，请刷新后重试。");
            _resources[resource.Id] = resource;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<VideoChannel>> ListChannelsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<VideoChannel>>(_channels.Values
                .Where(item => item.TenantId == tenantId)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray());
        }
    }

    public ValueTask<VideoChannel?> FindChannelAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _channels.GetValueOrDefault(channelId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask AddChannelAsync(VideoChannel channel, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_channels.Values.Any(item => item.TenantId == channel.TenantId
                && item.ResourceId == channel.ResourceId
                && string.Equals(item.ChannelCode, channel.ChannelCode, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DomainRuleException("video.channel_code_duplicate", "同一视频资源内的通道编码不能重复。");
            }
            _channels.Add(channel.Id, channel);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateChannelAsync(
        VideoChannel channel,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _channels.GetValueOrDefault(channel.Id);
            if (current is null || current.TenantId != channel.TenantId)
                throw new DomainRuleException("video.channel_not_found", "视频通道不存在。");
            if (current.Revision != expectedRevision)
                throw new DomainRuleException("video.channel_revision_conflict", "视频通道已被其他操作修改，请刷新后重试。");
            _channels[channel.Id] = channel;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<VideoRecording>> ListRecordingsAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<VideoRecording>>(_recordings.Values
                .Where(item => item.TenantId == tenantId && item.ChannelId == channelId)
                .OrderByDescending(item => item.StartedAt)
                .ToArray());
        }
    }

    public ValueTask UpsertRecordingsAsync(
        IReadOnlyList<VideoRecording> recordings,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            foreach (var recording in recordings)
            {
                var existing = _recordings.Values.SingleOrDefault(item =>
                    item.TenantId == recording.TenantId
                    && item.ChannelId == recording.ChannelId
                    && item.StartedAt == recording.StartedAt);
                _recordings[existing?.Id ?? recording.Id] = existing is null ? recording : recording with { Id = existing.Id };
            }
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask AddGrantAsync(VideoPlaybackGrant grant, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _grants.Add(grant.Id, grant);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<VideoPlaybackGrant?> FindGrantAsync(
        Guid tenantId,
        Guid grantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _grants.GetValueOrDefault(grantId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask<VideoPlaybackGrant?> FindGrantByTokenHashAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_grants.Values.SingleOrDefault(item =>
                string.Equals(item.TokenHash, tokenHash, StringComparison.Ordinal)));
        }
    }

    public ValueTask UpdateGrantAsync(VideoPlaybackGrant grant, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_grants.ContainsKey(grant.Id))
                throw new DomainRuleException("video.grant_not_found", "播放授权不存在。");
            _grants[grant.Id] = grant;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask PurgeExpiredGrantsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            foreach (var id in _grants.Values.Where(item => item.ExpiresAt < olderThan).Select(item => item.Id).ToArray())
                _grants.Remove(id);
        }
        return ValueTask.CompletedTask;
    }
}
