using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Video;
using Npgsql;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlVideoStore(ISqlSugarClient database) : IVideoStore
{
    public async ValueTask<IReadOnlyList<VideoResource>> ListResourcesAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        (await database.Queryable<VideoResourceRecord>()
            .Where(item => item.TenantId == tenantId)
            .OrderBy(item => item.Name)
            .ToListAsync(cancellationToken))
        .Select(ToDomain)
        .ToArray();

    public async ValueTask<VideoResource?> FindResourceAsync(
        Guid tenantId,
        Guid resourceId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<VideoResourceRecord>()
            .Where(item => item.TenantId == tenantId && item.Id == resourceId)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask AddResourceAsync(VideoResource resource, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.Insertable(ToRecord(resource)).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            throw new DomainRuleException("video.resource_name_duplicate", "同一租户内的视频资源名称不能重复。");
        }
    }

    public async ValueTask UpdateResourceAsync(
        VideoResource resource,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var affected = await database.Updateable(ToRecord(resource))
            .Where(item => item.TenantId == resource.TenantId
                && item.Id == resource.Id
                && item.Revision == expectedRevision)
            .ExecuteCommandAsync(cancellationToken);
        if (affected != 1)
            throw new DomainRuleException("video.resource_revision_conflict", "视频资源已被其他操作修改，请刷新后重试。");
    }

    public async ValueTask<IReadOnlyList<VideoChannel>> ListChannelsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        (await database.Queryable<VideoChannelRecord>()
            .Where(item => item.TenantId == tenantId)
            .OrderBy(item => item.Name)
            .ToListAsync(cancellationToken))
        .Select(ToDomain)
        .ToArray();

    public async ValueTask<VideoChannel?> FindChannelAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<VideoChannelRecord>()
            .Where(item => item.TenantId == tenantId && item.Id == channelId)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask AddChannelAsync(VideoChannel channel, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.Insertable(ToRecord(channel)).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            throw new DomainRuleException("video.channel_code_duplicate", "同一视频资源内的通道编码不能重复。");
        }
    }

    public async ValueTask UpdateChannelAsync(
        VideoChannel channel,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var affected = await database.Updateable(ToRecord(channel))
            .Where(item => item.TenantId == channel.TenantId
                && item.Id == channel.Id
                && item.Revision == expectedRevision)
            .ExecuteCommandAsync(cancellationToken);
        if (affected != 1)
            throw new DomainRuleException("video.channel_revision_conflict", "视频通道已被其他操作修改，请刷新后重试。");
    }

    public async ValueTask<IReadOnlyList<VideoRecording>> ListRecordingsAsync(
        Guid tenantId,
        Guid channelId,
        CancellationToken cancellationToken = default) =>
        (await database.Queryable<VideoRecordingRecord>()
            .Where(item => item.TenantId == tenantId && item.ChannelId == channelId)
            .OrderByDescending(item => item.StartedAt)
            .ToListAsync(cancellationToken))
        .Select(ToDomain)
        .ToArray();

    public async ValueTask UpsertRecordingsAsync(
        IReadOnlyList<VideoRecording> recordings,
        CancellationToken cancellationToken = default)
    {
        foreach (var recording in recordings)
        {
            var existing = await database.Queryable<VideoRecordingRecord>()
                .Where(item => item.TenantId == recording.TenantId
                    && item.ChannelId == recording.ChannelId
                    && item.StartedAt == recording.StartedAt)
                .FirstAsync(cancellationToken);
            if (existing is null)
                await database.Insertable(ToRecord(recording)).ExecuteCommandAsync(cancellationToken);
            else
            {
                existing.DurationSeconds = recording.DurationSeconds;
                existing.IndexedAt = recording.IndexedAt;
                await database.Updateable(existing).ExecuteCommandAsync(cancellationToken);
            }
        }
    }

    public async ValueTask AddGrantAsync(VideoPlaybackGrant grant, CancellationToken cancellationToken = default) =>
        _ = await database.Insertable(ToRecord(grant)).ExecuteCommandAsync(cancellationToken);

    public async ValueTask<VideoPlaybackGrant?> FindGrantAsync(
        Guid tenantId,
        Guid grantId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<VideoPlaybackGrantRecord>()
            .Where(item => item.TenantId == tenantId && item.Id == grantId)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask<VideoPlaybackGrant?> FindGrantByTokenHashAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<VideoPlaybackGrantRecord>()
            .Where(item => item.TokenHash == tokenHash)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask UpdateGrantAsync(
        VideoPlaybackGrant grant,
        CancellationToken cancellationToken = default) =>
        _ = await database.Updateable(ToRecord(grant))
            .Where(item => item.Id == grant.Id && item.TenantId == grant.TenantId)
            .ExecuteCommandAsync(cancellationToken);

    public async ValueTask PurgeExpiredGrantsAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default) =>
        _ = await database.Deleteable<VideoPlaybackGrantRecord>()
            .Where(item => item.ExpiresAt < olderThan)
            .ExecuteCommandAsync(cancellationToken);

    private static bool IsUniqueViolation(Exception exception) =>
        PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState == PostgresErrorCodes.UniqueViolation;

    private static VideoResourceRecord ToRecord(VideoResource value) => new()
    {
        Id = value.Id,
        TenantId = value.TenantId,
        Name = value.Name,
        Kind = (short)value.Kind,
        DeviceId = value.DeviceId,
        AssetNodeId = value.AssetNodeId,
        Vendor = value.Vendor,
        Model = value.Model,
        SerialNumber = value.SerialNumber,
        Status = (short)value.Status,
        CreatedAt = value.CreatedAt,
        UpdatedAt = value.UpdatedAt,
        Revision = value.Revision,
    };

    private static VideoResource ToDomain(VideoResourceRecord value) => new(
        value.Id, value.TenantId, value.Name, (VideoResourceKind)value.Kind,
        value.DeviceId, value.AssetNodeId, value.Vendor, value.Model, value.SerialNumber,
        (VideoResourceStatus)value.Status, value.CreatedAt, value.UpdatedAt, value.Revision);

    private static VideoChannelRecord ToRecord(VideoChannel value) => new()
    {
        Id = value.Id,
        TenantId = value.TenantId,
        ResourceId = value.ResourceId,
        Name = value.Name,
        ChannelCode = value.ChannelCode,
        MediaNodeId = value.MediaNodeId,
        StreamPath = value.StreamPath,
        ProtectedSourceUri = value.ProtectedSourceUri,
        SourceLabel = value.SourceLabel,
        RecordingEnabled = value.RecordingEnabled,
        Status = (short)value.Status,
        LastError = value.LastError,
        LastSynchronizedAt = value.LastSynchronizedAt,
        CreatedAt = value.CreatedAt,
        UpdatedAt = value.UpdatedAt,
        Revision = value.Revision,
    };

    private static VideoChannel ToDomain(VideoChannelRecord value) => new(
        value.Id, value.TenantId, value.ResourceId, value.Name, value.ChannelCode,
        value.MediaNodeId, value.StreamPath, value.ProtectedSourceUri, value.SourceLabel,
        value.RecordingEnabled, (VideoChannelStatus)value.Status, value.LastError,
        value.LastSynchronizedAt, value.CreatedAt, value.UpdatedAt, value.Revision);

    private static VideoRecordingRecord ToRecord(VideoRecording value) => new()
    {
        Id = value.Id,
        TenantId = value.TenantId,
        ChannelId = value.ChannelId,
        StartedAt = value.StartedAt,
        DurationSeconds = value.DurationSeconds,
        IndexedAt = value.IndexedAt,
    };

    private static VideoRecording ToDomain(VideoRecordingRecord value) => new(
        value.Id, value.TenantId, value.ChannelId, value.StartedAt, value.DurationSeconds, value.IndexedAt);

    private static VideoPlaybackGrantRecord ToRecord(VideoPlaybackGrant value) => new()
    {
        Id = value.Id,
        TenantId = value.TenantId,
        ChannelId = value.ChannelId,
        RecordingId = value.RecordingId,
        SubjectId = value.SubjectId,
        Protocol = (short)value.Protocol,
        TokenHash = value.TokenHash,
        CreatedAt = value.CreatedAt,
        ExpiresAt = value.ExpiresAt,
        RevokedAt = value.RevokedAt,
    };

    private static VideoPlaybackGrant ToDomain(VideoPlaybackGrantRecord value) => new(
        value.Id, value.TenantId, value.ChannelId, value.RecordingId, value.SubjectId,
        (VideoPlaybackProtocol)value.Protocol, value.TokenHash, value.CreatedAt, value.ExpiresAt, value.RevokedAt);
}

[SugarTable("video_resources")]
internal sealed class VideoResourceRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)] public Guid Id { get; set; }
    [SugarColumn(ColumnName = "tenant_id")] public Guid TenantId { get; set; }
    [SugarColumn(ColumnName = "name")] public string Name { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "kind")] public short Kind { get; set; }
    [SugarColumn(ColumnName = "device_id")] public Guid? DeviceId { get; set; }
    [SugarColumn(ColumnName = "asset_node_id")] public Guid? AssetNodeId { get; set; }
    [SugarColumn(ColumnName = "vendor")] public string? Vendor { get; set; }
    [SugarColumn(ColumnName = "model")] public string? Model { get; set; }
    [SugarColumn(ColumnName = "serial_number")] public string? SerialNumber { get; set; }
    [SugarColumn(ColumnName = "status")] public short Status { get; set; }
    [SugarColumn(ColumnName = "created_at")] public DateTimeOffset CreatedAt { get; set; }
    [SugarColumn(ColumnName = "updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    [SugarColumn(ColumnName = "revision")] public long Revision { get; set; }
}

[SugarTable("video_channels")]
internal sealed class VideoChannelRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)] public Guid Id { get; set; }
    [SugarColumn(ColumnName = "tenant_id")] public Guid TenantId { get; set; }
    [SugarColumn(ColumnName = "resource_id")] public Guid ResourceId { get; set; }
    [SugarColumn(ColumnName = "name")] public string Name { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "channel_code")] public string ChannelCode { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "media_node_id")] public string MediaNodeId { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "stream_path")] public string StreamPath { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "protected_source_uri")] public string ProtectedSourceUri { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "source_label")] public string SourceLabel { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "recording_enabled")] public bool RecordingEnabled { get; set; }
    [SugarColumn(ColumnName = "status")] public short Status { get; set; }
    [SugarColumn(ColumnName = "last_error")] public string? LastError { get; set; }
    [SugarColumn(ColumnName = "last_synchronized_at")] public DateTimeOffset? LastSynchronizedAt { get; set; }
    [SugarColumn(ColumnName = "created_at")] public DateTimeOffset CreatedAt { get; set; }
    [SugarColumn(ColumnName = "updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    [SugarColumn(ColumnName = "revision")] public long Revision { get; set; }
}

[SugarTable("video_recordings")]
internal sealed class VideoRecordingRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)] public Guid Id { get; set; }
    [SugarColumn(ColumnName = "tenant_id")] public Guid TenantId { get; set; }
    [SugarColumn(ColumnName = "channel_id")] public Guid ChannelId { get; set; }
    [SugarColumn(ColumnName = "started_at")] public DateTimeOffset StartedAt { get; set; }
    [SugarColumn(ColumnName = "duration_seconds")] public decimal DurationSeconds { get; set; }
    [SugarColumn(ColumnName = "indexed_at")] public DateTimeOffset IndexedAt { get; set; }
}

[SugarTable("video_playback_grants")]
internal sealed class VideoPlaybackGrantRecord
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true)] public Guid Id { get; set; }
    [SugarColumn(ColumnName = "tenant_id")] public Guid TenantId { get; set; }
    [SugarColumn(ColumnName = "channel_id")] public Guid ChannelId { get; set; }
    [SugarColumn(ColumnName = "recording_id")] public Guid? RecordingId { get; set; }
    [SugarColumn(ColumnName = "subject_id")] public string SubjectId { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "protocol")] public short Protocol { get; set; }
    [SugarColumn(ColumnName = "token_hash")] public string TokenHash { get; set; } = string.Empty;
    [SugarColumn(ColumnName = "created_at")] public DateTimeOffset CreatedAt { get; set; }
    [SugarColumn(ColumnName = "expires_at")] public DateTimeOffset ExpiresAt { get; set; }
    [SugarColumn(ColumnName = "revoked_at")] public DateTimeOffset? RevokedAt { get; set; }
}
