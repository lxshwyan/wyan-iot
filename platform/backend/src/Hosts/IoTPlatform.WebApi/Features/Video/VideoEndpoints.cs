using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Assets;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Video;

namespace IoTPlatform.WebApi;

internal static class VideoEndpoints
{
    public static IEndpointRouteBuilder MapVideoEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/video").WithTags("Video");
        group.MapGet("/catalogue", GetCatalogueAsync).WithName("GetVideoCatalogue");
        group.MapGet("/media-nodes", ListMediaNodesAsync).WithName("ListMediaNodes");
        group.MapPost("/resources", CreateResourceAsync).WithName("CreateVideoResource");
        group.MapPost("/channels", CreateChannelAsync).WithName("CreateVideoChannel");
        group.MapPost("/channels/{channelId:guid}/synchronize", SynchronizeChannelAsync).WithName("SynchronizeVideoChannel");
        group.MapPost("/channels/{channelId:guid}/disable", DisableChannelAsync).WithName("DisableVideoChannel");
        group.MapGet("/channels/{channelId:guid}/recordings", ListRecordingsAsync).WithName("ListVideoRecordings");
        group.MapPost("/channels/{channelId:guid}/recordings/synchronize", SynchronizeRecordingsAsync).WithName("SynchronizeVideoRecordings");
        group.MapPost("/channels/{channelId:guid}/playback-grants", IssueGrantAsync).WithName("IssueVideoPlaybackGrant");
        group.MapPost("/playback-grants/{grantId:guid}/revoke", RevokeGrantAsync).WithName("RevokeVideoPlaybackGrant");
        group.MapPost("/media-authorize", AuthorizeMediaAsync).AllowAnonymous().WithName("AuthorizeMediaNodeRequest");
        return endpoints;
    }

    private static async Task<IResult> GetCatalogueAsync(
        Guid tenantId,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.VideoRead, "video-resource", cancellationToken: cancellationToken);
        var resources = await video.ListResourcesAsync(tenantId, cancellationToken);
        var channels = await video.ListChannelsAsync(tenantId, cancellationToken);
        return Results.Ok(new
        {
            resources = resources.Select(ToResourceResponse),
            channels = channels.Select(ToChannelResponse),
            summary = new
            {
                resources = resources.Count,
                channels = channels.Count,
                readyChannels = channels.Count(item => item.Status == VideoChannelStatus.Ready),
                recordingChannels = channels.Count(item => item.RecordingEnabled),
                failedChannels = channels.Count(item => item.Status == VideoChannelStatus.Failed),
            },
        });
    }

    private static async Task<IResult> ListMediaNodesAsync(
        Guid tenantId,
        HttpContext context,
        IMediaNodeCatalog nodes,
        IMediaNodeClient client,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.VideoRead, "media-node", cancellationToken: cancellationToken);
        var result = new List<object>();
        foreach (var node in nodes.List())
        {
            var health = node.Enabled
                ? await client.CheckAsync(node, cancellationToken)
                : new MediaNodeHealth(false, null, "节点已停用。");
            result.Add(new
            {
                node.Id,
                node.Name,
                node.Enabled,
                capabilities = node.Capabilities.Order(StringComparer.Ordinal),
                health.Online,
                health.Version,
                health.Error,
            });
        }
        return Results.Ok(result);
    }

    private static async Task<IResult> CreateResourceAsync(
        CreateVideoResourceRequest request,
        HttpContext context,
        VideoService video,
        DeviceService devices,
        AssetService assets,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.VideoManage, "video-resource", cancellationToken: cancellationToken);
        if (request.DeviceId is { } deviceId)
            _ = await devices.GetRequiredAsync(request.TenantId, deviceId, cancellationToken);
        if (request.AssetNodeId is { } nodeId)
        {
            var catalogue = await assets.LoadAsync(request.TenantId, cancellationToken);
            if (!catalogue.Nodes.Any(item => item.Id == nodeId))
                throw new ResourceNotFoundException("video.asset_node_not_found", "视频资源关联的资产节点不存在。");
        }
        var resource = await video.CreateResourceAsync(
            request.TenantId, request.Name, ParseEnum<VideoResourceKind>(request.Kind, "video.resource_kind_invalid"),
            request.DeviceId, request.AssetNodeId, request.Vendor, request.Model, request.SerialNumber, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.VideoManage, "video-resource", resource.Id,
            $"video resource created: {resource.Kind}/{resource.Name}", cancellationToken);
        return Results.Created($"/api/v1/video/resources/{resource.Id}", ToResourceResponse(resource));
    }

    private static async Task<IResult> CreateChannelAsync(
        CreateVideoChannelRequest request,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.VideoManage, "video-resource", request.ResourceId, cancellationToken);
        var channel = await video.CreateChannelAsync(
            request.TenantId, request.ResourceId, request.Name, request.ChannelCode,
            request.SourceUri, request.RecordingEnabled, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.VideoManage, "video-channel", channel.Id,
            $"video channel created: {channel.ChannelCode}/{channel.Status}", cancellationToken);
        return Results.Created($"/api/v1/video/channels/{channel.Id}", ToChannelResponse(channel));
    }

    private static async Task<IResult> SynchronizeChannelAsync(
        Guid channelId,
        Guid tenantId,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, tenantId, PlatformActions.VideoManage, "video-channel", channelId, cancellationToken);
        var channel = await video.SynchronizeChannelAsync(tenantId, channelId, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, tenantId, PlatformActions.VideoManage, "video-channel", channelId,
            $"video channel synchronized: {channel.Status}", cancellationToken);
        return Results.Ok(ToChannelResponse(channel));
    }

    private static async Task<IResult> DisableChannelAsync(
        Guid channelId,
        DisableVideoChannelRequest request,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.VideoManage, "video-channel", channelId, cancellationToken);
        var channel = await video.DisableChannelAsync(
            request.TenantId, channelId, request.ExpectedRevision, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.VideoManage, "video-channel", channelId,
            "video channel disabled", cancellationToken);
        return Results.Ok(ToChannelResponse(channel));
    }

    private static async Task<IResult> ListRecordingsAsync(
        Guid channelId,
        Guid tenantId,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.VideoRead, "video-channel", channelId, cancellationToken);
        return Results.Ok((await video.ListRecordingsAsync(tenantId, channelId, cancellationToken)).Select(ToRecordingResponse));
    }

    private static async Task<IResult> SynchronizeRecordingsAsync(
        Guid channelId,
        Guid tenantId,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, tenantId, PlatformActions.VideoManage, "video-channel", channelId, cancellationToken);
        var recordings = await video.SynchronizeRecordingsAsync(tenantId, channelId, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, tenantId, PlatformActions.VideoManage, "video-channel", channelId,
            $"video recordings synchronized: {recordings.Count}", cancellationToken);
        return Results.Ok(recordings.Select(ToRecordingResponse));
    }

    private static async Task<IResult> IssueGrantAsync(
        Guid channelId,
        IssueVideoPlaybackGrantRequest request,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.VideoPlay, "video-channel", channelId, cancellationToken);
        var issued = await video.IssuePlaybackGrantAsync(
            request.TenantId, channelId, request.RecordingId,
            ParseEnum<VideoPlaybackProtocol>(request.Protocol, "video.protocol_invalid"),
            actor.SubjectId, request.LifetimeSeconds ?? 120, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.VideoPlay, "video-playback-grant", issued.Grant.Id,
            $"video playback grant issued: {issued.Grant.Protocol}; expires {issued.Grant.ExpiresAt:O}", cancellationToken);
        return Results.Created($"/api/v1/video/playback-grants/{issued.Grant.Id}", new
        {
            issued.Grant.Id,
            issued.Grant.TenantId,
            issued.Grant.ChannelId,
            issued.Grant.RecordingId,
            protocol = issued.Grant.Protocol.ToString(),
            issued.Grant.CreatedAt,
            issued.Grant.ExpiresAt,
            playbackUrl = issued.PlaybackUri.AbsoluteUri,
            issued.Token,
        });
    }

    private static async Task<IResult> RevokeGrantAsync(
        Guid grantId,
        Guid tenantId,
        HttpContext context,
        VideoService video,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, tenantId, PlatformActions.VideoPlay, "video-playback-grant", grantId, cancellationToken);
        await video.RevokeGrantAsync(tenantId, grantId, cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, tenantId, PlatformActions.VideoPlay, "video-playback-grant", grantId,
            "video playback grant revoked", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> AuthorizeMediaAsync(
        MediaNodeAuthorizationPayload request,
        VideoService video,
        CancellationToken cancellationToken) =>
        await video.AuthorizeMediaAsync(
            new MediaAuthorizationRequest(request.Token, request.Action, request.Path, request.Protocol, request.Query),
            cancellationToken)
            ? Results.Ok()
            : Results.Unauthorized();

    private static object ToResourceResponse(VideoResource item) => new
    {
        item.Id,
        item.TenantId,
        item.Name,
        kind = item.Kind.ToString(),
        item.DeviceId,
        item.AssetNodeId,
        item.Vendor,
        item.Model,
        item.SerialNumber,
        status = item.Status.ToString(),
        item.CreatedAt,
        item.UpdatedAt,
        item.Revision,
    };

    private static object ToChannelResponse(VideoChannel item) => new
    {
        item.Id,
        item.TenantId,
        item.ResourceId,
        item.Name,
        item.ChannelCode,
        item.MediaNodeId,
        item.StreamPath,
        item.SourceLabel,
        item.RecordingEnabled,
        status = item.Status.ToString(),
        item.LastError,
        item.LastSynchronizedAt,
        item.CreatedAt,
        item.UpdatedAt,
        item.Revision,
    };

    private static object ToRecordingResponse(VideoRecording item) => new
    {
        item.Id,
        item.TenantId,
        item.ChannelId,
        item.StartedAt,
        item.EndedAt,
        item.DurationSeconds,
        item.IndexedAt,
    };

    private static T ParseEnum<T>(string value, string code) where T : struct, Enum
    {
        if (!Enum.TryParse<T>(value, true, out var parsed) || !Enum.IsDefined(parsed))
            throw new DomainRuleException(code, "请求中的枚举值无效。");
        return parsed;
    }
}

internal sealed record CreateVideoResourceRequest(
    Guid TenantId,
    string Name,
    string Kind,
    Guid? DeviceId,
    Guid? AssetNodeId,
    string? Vendor,
    string? Model,
    string? SerialNumber);

internal sealed record CreateVideoChannelRequest(
    Guid TenantId,
    Guid ResourceId,
    string Name,
    string ChannelCode,
    string SourceUri,
    bool RecordingEnabled);

internal sealed record DisableVideoChannelRequest(Guid TenantId, long ExpectedRevision);

internal sealed record IssueVideoPlaybackGrantRequest(
    Guid TenantId,
    string Protocol,
    Guid? RecordingId,
    int? LifetimeSeconds);

internal sealed record MediaNodeAuthorizationPayload(
    string? Token,
    string? Action,
    string? Path,
    string? Protocol,
    string? Query);

internal sealed class VideoGrantRetentionWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<VideoGrantRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await PurgeAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stoppingToken)) await PurgeAsync(stoppingToken);
    }

    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<VideoService>()
                .PurgeExpiredGrantsAsync(timeProvider.GetUtcNow().AddHours(-24), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to purge expired video playback grants.");
        }
    }
}
