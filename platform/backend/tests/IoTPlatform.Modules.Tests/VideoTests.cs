using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Video;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class VideoTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 18, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Video_channel_provisions_without_exposing_source_and_grants_are_scoped_and_revocable()
    {
        var store = new InMemoryVideoStore();
        var media = new FakeMediaNodeClient();
        var service = CreateService(store, media);
        var tenantId = Guid.NewGuid();
        var resource = await service.CreateResourceAsync(
            tenantId, "A 区入口摄像头", VideoResourceKind.Camera,
            null, null, "Vendor", "IPC-01", "CAM-001");

        var channel = await service.CreateChannelAsync(
            tenantId, resource.Id, "主码流", "CH-01",
            "rtsp://operator:top-secret@camera.local:8554/live/main?session=hidden",
            recordingEnabled: true);

        Assert.Equal(VideoChannelStatus.Ready, channel.Status);
        Assert.DoesNotContain("operator", channel.SourceLabel, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", channel.SourceLabel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("session", channel.SourceLabel, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(media.LastProvisioned?.SourceUri, channel.ProtectedSourceUri);
        Assert.Contains("top-secret", media.LastProvisioned?.SourceUri, StringComparison.Ordinal);

        var issued = await service.IssuePlaybackGrantAsync(
            tenantId, channel.Id, null, VideoPlaybackProtocol.Hls, "viewer-01", 120);
        Assert.StartsWith("vpg_", issued.Token, StringComparison.Ordinal);
        Assert.DoesNotContain(issued.Token, issued.PlaybackUri.AbsoluteUri, StringComparison.Ordinal);
        Assert.True(await service.AuthorizeMediaAsync(new MediaAuthorizationRequest(
            issued.Token, "read", channel.StreamPath, "hls", null)));
        Assert.False(await service.AuthorizeMediaAsync(new MediaAuthorizationRequest(
            issued.Token, "read", channel.StreamPath, "webrtc", null)));
        Assert.False(await service.AuthorizeMediaAsync(new MediaAuthorizationRequest(
            issued.Token, "read", "another-path", "hls", null)));

        await service.RevokeGrantAsync(tenantId, issued.Grant.Id);
        Assert.False(await service.AuthorizeMediaAsync(new MediaAuthorizationRequest(
            issued.Token, "read", channel.StreamPath, "hls", null)));
    }

    [Fact]
    public async Task Recording_index_comes_from_media_node_and_recording_grant_uses_short_lived_query_token()
    {
        var store = new InMemoryVideoStore();
        var media = new FakeMediaNodeClient
        {
            Recordings =
            [
                new MediaRecordingSpan(Now.AddHours(-1), 60.5m),
                new MediaRecordingSpan(Now.AddMinutes(-10), 32m),
            ],
        };
        var service = CreateService(store, media);
        var tenantId = Guid.NewGuid();
        var resource = await service.CreateResourceAsync(
            tenantId, "录像机", VideoResourceKind.NetworkVideoRecorder,
            null, null, null, null, null);
        var channel = await service.CreateChannelAsync(
            tenantId, resource.Id, "一号通道", "1", "rtsp://nvr.local/cam/1", true);

        var recordings = await service.SynchronizeRecordingsAsync(tenantId, channel.Id);
        Assert.Equal(2, recordings.Count);
        var selected = recordings[0];
        var issued = await service.IssuePlaybackGrantAsync(
            tenantId, channel.Id, selected.Id, VideoPlaybackProtocol.Recording, "viewer-02", 90);

        Assert.Contains("format=mp4", issued.PlaybackUri.Query, StringComparison.Ordinal);
        Assert.Contains("grant=", issued.PlaybackUri.Query, StringComparison.Ordinal);
        Assert.True(await service.AuthorizeMediaAsync(new MediaAuthorizationRequest(
            null, "playback", string.Empty, string.Empty,
            $"path={Uri.EscapeDataString(channel.StreamPath)}&grant={Uri.EscapeDataString(issued.Token)}")));
    }

    [Fact]
    public async Task Disabling_a_channel_removes_the_media_path_and_invalidates_existing_grants()
    {
        var store = new InMemoryVideoStore();
        var media = new FakeMediaNodeClient();
        var service = CreateService(store, media);
        var tenantId = Guid.NewGuid();
        var resource = await service.CreateResourceAsync(
            tenantId, "停用测试摄像头", VideoResourceKind.Camera,
            null, null, null, null, null);
        var channel = await service.CreateChannelAsync(
            tenantId, resource.Id, "主码流", "CH-01", "rtsp://camera.local/live", false);
        var issued = await service.IssuePlaybackGrantAsync(
            tenantId, channel.Id, null, VideoPlaybackProtocol.WebRtc, "operator-01", 60);

        var disabled = await service.DisableChannelAsync(tenantId, channel.Id, channel.Revision);

        Assert.Equal(VideoChannelStatus.Disabled, disabled.Status);
        Assert.Equal(channel.StreamPath, media.LastRemovedPath);
        Assert.False(await service.AuthorizeMediaAsync(new MediaAuthorizationRequest(
            issued.Token, "read", channel.StreamPath, "webrtc", null)));
        await Assert.ThrowsAsync<IoTPlatform.BuildingBlocks.Domain.DomainRuleException>(async () =>
            await service.SynchronizeChannelAsync(tenantId, channel.Id));
    }

    private static VideoService CreateService(InMemoryVideoStore store, FakeMediaNodeClient media) => new(
        store,
        new TestVideoSecretProtector(),
        new TestMediaNodeCatalog(),
        media,
        new SystemIdGenerator(),
        new FixedTimeProvider(Now));

    private sealed class TestVideoSecretProtector : IVideoSecretProtector
    {
        public string Protect(string plaintext) => "protected::" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue[11..]));
    }

    private sealed class TestMediaNodeCatalog : IMediaNodeCatalog
    {
        private readonly MediaNodeDescriptor _node = new(
            "media-01", "Media 01",
            new Uri("http://media.local:9997/"),
            new Uri("http://media.local:9996/"),
            new Uri("http://media.local:8888/"),
            new Uri("http://media.local:8889/"),
            new Uri("http://media.local:9996/"),
            "test-media-node-token-000001", true,
            new HashSet<string>(["rtsp-pull", "hls", "webrtc", "recording"], StringComparer.Ordinal));

        public IReadOnlyList<MediaNodeDescriptor> List() => [_node];
        public MediaNodeDescriptor GetRequired(string nodeId) => _node;
        public MediaNodeDescriptor SelectRequired(params string[] capabilities) => _node;
        public bool VerifyApiToken(string token) => token == _node.ApiToken;
    }

    private sealed class FakeMediaNodeClient : IMediaNodeClient
    {
        public MediaPathConfiguration? LastProvisioned { get; private set; }
        public string? LastRemovedPath { get; private set; }
        public IReadOnlyList<MediaRecordingSpan> Recordings { get; init; } = [];

        public ValueTask<MediaNodeHealth> CheckAsync(MediaNodeDescriptor node, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new MediaNodeHealth(true, "test", null));

        public ValueTask ProvisionAsync(MediaNodeDescriptor node, MediaPathConfiguration path, CancellationToken cancellationToken = default)
        {
            LastProvisioned = path;
            return ValueTask.CompletedTask;
        }

        public ValueTask RemoveAsync(MediaNodeDescriptor node, string streamPath, CancellationToken cancellationToken = default)
        {
            LastRemovedPath = streamPath;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<MediaRecordingSpan>> ListRecordingsAsync(
            MediaNodeDescriptor node,
            string streamPath,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(Recordings);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
