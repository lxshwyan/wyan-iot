using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Video;
using Microsoft.AspNetCore.DataProtection;

namespace IoTPlatform.WebApi;

internal sealed class DataProtectionVideoSecretProtector(IDataProtectionProvider provider) : IVideoSecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("IoTPlatform.Video.SourceUri.v1");
    public string Protect(string plaintext) => _protector.Protect(plaintext);
    public string Unprotect(string protectedValue) => _protector.Unprotect(protectedValue);
}

internal sealed class ConfiguredMediaNodeCatalog : IMediaNodeCatalog
{
    private readonly IReadOnlyList<MediaNodeDescriptor> _nodes;

    public ConfiguredMediaNodeCatalog(IConfiguration configuration)
    {
        _nodes = configuration.GetSection("Video:Nodes").GetChildren()
            .Select(ReadNode)
            .ToArray();
        if (_nodes.GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Video:Nodes contains duplicate node identifiers.");
    }

    public IReadOnlyList<MediaNodeDescriptor> List() => _nodes;

    public MediaNodeDescriptor GetRequired(string nodeId) =>
        _nodes.FirstOrDefault(item => string.Equals(item.Id, nodeId, StringComparison.OrdinalIgnoreCase))
        ?? throw new DomainRuleException("video.media_node_not_found", "视频通道绑定的媒体节点不存在或未配置。");

    public MediaNodeDescriptor SelectRequired(params string[] capabilities) =>
        _nodes.FirstOrDefault(item => item.Enabled && capabilities.All(item.Capabilities.Contains))
        ?? throw new DomainRuleException(
            "video.media_node_unavailable",
            "当前没有启用且能力匹配的媒体节点；无视频项目不需要配置，启用视频时请加载独立媒体节点配置。");

    public bool VerifyApiToken(string token)
    {
        var candidate = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return _nodes.Where(item => item.Enabled).Any(item =>
            CryptographicOperations.FixedTimeEquals(
                candidate,
                SHA256.HashData(Encoding.UTF8.GetBytes(item.ApiToken))));
    }

    private static MediaNodeDescriptor ReadNode(IConfigurationSection section)
    {
        var id = Required(section["Id"], "Id");
        var name = Required(section["Name"] ?? id, "Name");
        var token = Required(section["ApiToken"], "ApiToken");
        if (token.Length < 24)
            throw new InvalidOperationException($"Video node {id} ApiToken must contain at least 24 characters.");
        var capabilities = section.GetSection("Capabilities").Get<string[]>()
            ?? ["rtsp-pull", "hls", "webrtc", "recording"];
        return new MediaNodeDescriptor(
            id,
            name,
            ReadBaseUri(section["ManagementBaseUri"], "ManagementBaseUri"),
            ReadBaseUri(section["PlaybackBaseUri"], "PlaybackBaseUri"),
            ReadBaseUri(section["PublicHlsBaseUri"], "PublicHlsBaseUri"),
            ReadBaseUri(section["PublicWebRtcBaseUri"], "PublicWebRtcBaseUri"),
            ReadBaseUri(section["PublicPlaybackBaseUri"], "PublicPlaybackBaseUri"),
            token,
            section.GetValue("Enabled", true),
            new HashSet<string>(capabilities.Select(item => item.Trim().ToLowerInvariant()), StringComparer.Ordinal));
    }

    private static Uri ReadBaseUri(string? value, string field)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.Host.Length == 0
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException($"Video node {field} must be an absolute HTTP(S) base URI without credentials or query parameters.");
        }
        return uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    private static string Required(string? value, string field)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized))
            throw new InvalidOperationException($"Video node {field} is required.");
        return normalized;
    }
}

internal sealed class HttpMediaNodeClient(IHttpClientFactory clients) : IMediaNodeClient
{
    public async ValueTask<MediaNodeHealth> CheckAsync(
        MediaNodeDescriptor node,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = CreateRequest(node, HttpMethod.Get, new Uri(node.ManagementBaseUri, "v3/paths/list?page=0&itemsPerPage=1"));
            using var response = await clients.CreateClient("media-nodes")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode
                ? new MediaNodeHealth(true, response.Headers.Server.ToString(), null)
                : new MediaNodeHealth(false, null, $"媒体节点健康检查返回 HTTP {(int)response.StatusCode}。");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new MediaNodeHealth(false, null, $"无法连接媒体节点：{exception.Message}");
        }
    }

    public async ValueTask ProvisionAsync(
        MediaNodeDescriptor node,
        MediaPathConfiguration path,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            source = path.SourceUri,
            sourceOnDemand = true,
            sourceOnDemandStartTimeout = "15s",
            sourceOnDemandCloseAfter = "30s",
            rtspTransport = "tcp",
            record = path.RecordingEnabled,
        };
        var encodedPath = Uri.EscapeDataString(path.StreamPath);
        var added = await SendConfigurationAsync(
            node, HttpMethod.Post, $"v3/config/paths/add/{encodedPath}", payload, cancellationToken);
        if (!added)
        {
            var patched = await SendConfigurationAsync(
                node, HttpMethod.Patch, $"v3/config/paths/patch/{encodedPath}", payload, cancellationToken);
            if (!patched) throw new IOException("媒体节点拒绝新增或更新视频路径。");
        }
    }

    public async ValueTask RemoveAsync(
        MediaNodeDescriptor node,
        string streamPath,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            node,
            HttpMethod.Delete,
            new Uri(node.ManagementBaseUri, $"v3/config/paths/delete/{Uri.EscapeDataString(streamPath)}"));
        using var response = await clients.CreateClient("media-nodes")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
            throw new IOException($"媒体节点清理路径失败（HTTP {(int)response.StatusCode}）。");
    }

    public async ValueTask<IReadOnlyList<MediaRecordingSpan>> ListRecordingsAsync(
        MediaNodeDescriptor node,
        string streamPath,
        CancellationToken cancellationToken = default)
    {
        var target = new Uri(node.PlaybackBaseUri, $"list?path={Uri.EscapeDataString(streamPath)}");
        using var request = CreateRequest(node, HttpMethod.Get, target);
        using var response = await clients.CreateClient("media-nodes")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"媒体节点录像索引请求失败（HTTP {(int)response.StatusCode}）。");
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        if (payload.ValueKind != JsonValueKind.Array)
            throw new IOException("媒体节点返回了无法识别的录像索引。");
        return payload.EnumerateArray().Select(item => new MediaRecordingSpan(
            item.GetProperty("start").GetDateTimeOffset(),
            item.GetProperty("duration").GetDecimal())).ToArray();
    }

    private async ValueTask<bool> SendConfigurationAsync(
        MediaNodeDescriptor node,
        HttpMethod method,
        string relativeUri,
        object payload,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(node, method, new Uri(node.ManagementBaseUri, relativeUri));
        request.Content = JsonContent.Create(payload);
        using var response = await clients.CreateClient("media-nodes")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private static HttpRequestMessage CreateRequest(MediaNodeDescriptor node, HttpMethod method, Uri target)
    {
        var request = new HttpRequestMessage(method, target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", node.ApiToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
}
