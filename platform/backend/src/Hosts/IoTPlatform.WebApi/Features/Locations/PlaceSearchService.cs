using System.Globalization;
using System.Text.Json;
using IoTPlatform.Modules.Fleet;

namespace IoTPlatform.WebApi;

internal sealed record PlaceSearchResult(string Id, string Name, string Address, double Longitude, double Latitude);
internal sealed class PlaceSearchException(string code, string message, int status = 503) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

// User-submitted searches only. This gate/cache belongs to the deployment, not a tenant or browser.
internal sealed class PlaceSearchService(IHttpClientFactory clients, IConfiguration configuration, TimeProvider time) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (DateTimeOffset ExpiresAt, IReadOnlyList<PlaceSearchResult> Items)> _cache = new(StringComparer.Ordinal);
    private DateTimeOffset _nextRequestAt;
    internal const string DefaultEndpoint = "https://photon.komoot.io/api/";

    public async ValueTask<IReadOnlyList<PlaceSearchResult>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var keyword = query.Trim();
        if (keyword.Length is < 2 or > 120 || keyword.Any(char.IsControl))
            throw new PlaceSearchException("map.search_query_invalid", "请输入 2 到 120 个字符的地点或地址。", 400);
        if (!configuration.GetValue("MapSearch:Enabled", true))
            throw new PlaceSearchException("map.search_disabled", "地点搜索未启用，可以直接在地图选点。");
        var endpoint = configuration["MapSearch:Endpoint"] ?? DefaultEndpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new PlaceSearchException("map.search_configuration_invalid", "地点搜索配置无效，可以直接在地图选点。");
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken))
            throw new PlaceSearchException("map.search_busy", "地点搜索繁忙，请稍后重试或直接选点。", 429);
        try
        {
            var key = endpoint + "\n" + keyword.ToUpperInvariant();
            if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > time.GetUtcNow()) return cached.Items;
            var delay = _nextRequestAt - time.GetUtcNow();
            if (delay > TimeSpan.Zero) await Task.Delay(delay, time, cancellationToken);
            _nextRequestAt = time.GetUtcNow().AddMilliseconds(1200);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint.TrimEnd('/') + "/?q=" + Uri.EscapeDataString(keyword) + "&limit=6");
            using var response = await clients.CreateClient("place-search").SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new PlaceSearchException("map.search_provider_unavailable", "地点服务暂时不可用，可以直接在地图选点。", response.StatusCode == System.Net.HttpStatusCode.TooManyRequests ? 429 : 503);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var items = Parse(body);
            if (_cache.Count >= 256)
            {
                var oldest = _cache.MinBy(item => item.Value.ExpiresAt).Key;
                _cache.Remove(oldest);
            }
            _cache[key] = (time.GetUtcNow().AddHours(24), items);
            return items;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new PlaceSearchException("map.search_timeout", "地点搜索超时，可以重试或直接在地图选点。"); }
        catch (HttpRequestException)
        { throw new PlaceSearchException("map.search_provider_unavailable", "地点服务连接失败，可以直接在地图选点。"); }
        catch (JsonException)
        { throw new PlaceSearchException("map.search_response_invalid", "地点服务返回无效结果，可以直接在地图选点。"); }
        finally { _gate.Release(); }
    }

    internal static IReadOnlyList<PlaceSearchResult> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        var result = new List<PlaceSearchResult>();
        foreach (var feature in features.EnumerateArray().Take(6))
        {
            if (feature.ValueKind != JsonValueKind.Object || !feature.TryGetProperty("geometry", out var geometry) || geometry.ValueKind != JsonValueKind.Object
                || !geometry.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "Point"
                || !geometry.TryGetProperty("coordinates", out var coords) || coords.ValueKind != JsonValueKind.Array || coords.GetArrayLength() < 2
                || coords[0].ValueKind != JsonValueKind.Number || !coords[0].TryGetDouble(out var longitude)
                || coords[1].ValueKind != JsonValueKind.Number || !coords[1].TryGetDouble(out var latitude)
                || !DeviceLocation.ValidLongitude(longitude) || !DeviceLocation.ValidLatitude(latitude)
                || !feature.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object) continue;
            string Read(string name)
            {
                if (!properties.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return string.Empty;
                var text = (value.GetString() ?? string.Empty).Trim();
                return new string(text.Where(character => !char.IsControl(character)).Take(160).ToArray());
            }
            var address = string.Join(" · ", new[] { "country", "state", "city", "district", "street", "housenumber" }.Select(Read).Where(value => value.Length > 0).Distinct());
            var name = Read("name");
            if (name.Length == 0) name = Read("street");
            if (name.Length == 0) name = address[..Math.Min(address.Length, 160)];
            address = address[..Math.Min(address.Length, 500)];
            if (name.Length == 0) continue;
            var id = longitude.ToString("R", CultureInfo.InvariantCulture) + "," + latitude.ToString("R", CultureInfo.InvariantCulture) + "|" + name;
            if (result.Any(item => item.Id == id)) continue;
            result.Add(new(id, name, address, longitude, latitude));
        }
        return result;
    }

    public void Dispose() => _gate.Dispose();
}
