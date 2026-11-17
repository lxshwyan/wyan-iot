using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class PlaceSearchTests
{
    private const string Response = """
        {"type":"FeatureCollection","features":[
          {"geometry":{"type":"Point","coordinates":[113.3,23.1]},"properties":{"name":"中央公园","city":"广州","country":"中国"}},
          {"geometry":{"type":"Point","coordinates":[113.3,23.1]},"properties":{"name":"中央公园"}},
          {"geometry":{"type":"Point","coordinates":[181,0]},"properties":{"name":"invalid"}},
          {"geometry":{"type":"LineString","coordinates":[113,23]},"properties":{"name":"invalid"}},
          null,
          {"geometry":{"type":1,"coordinates":[113,23]},"properties":{"name":"invalid"}}
        ]}
        """;

    [Fact]
    public void Provider_results_are_validated_deduplicated_and_bounded()
    {
        var item = Assert.Single(PlaceSearchService.Parse(Response));
        Assert.Equal("中央公园", item.Name);
        Assert.Equal("中国 · 广州", item.Address);
        Assert.Equal(113.3, item.Longitude);
        Assert.Equal(23.1, item.Latitude);
        Assert.Throws<JsonException>(() => PlaceSearchService.Parse("[]"));
        Assert.Throws<JsonException>(() => PlaceSearchService.Parse("{}"));
        var colocated = PlaceSearchService.Parse("""
            {"features":[
              {"geometry":{"type":"Point","coordinates":[0,0]},"properties":{"name":"入口 A"}},
              {"geometry":{"type":"Point","coordinates":[0,0]},"properties":{"name":"入口 B"}}
            ]}
            """);
        Assert.Equal(2, colocated.Select(place => place.Id).Distinct().Count());
    }

    [Fact]
    public async Task Explicit_queries_are_encoded_cached_and_use_only_the_configured_provider()
    {
        var handler = new Handler(Response);
        using var client = new HttpClient(handler);
        using var service = Service(client);
        var first = await service.SearchAsync("a & b", CancellationToken.None);
        var second = await service.SearchAsync(" A & B ", CancellationToken.None);
        Assert.Same(first, second);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("photon.komoot.io", handler.LastUri!.Host);
        Assert.Contains("q=a%20%26%20b", handler.LastUri.AbsoluteUri);
        Assert.Contains("limit=6", handler.LastUri.Query);
    }

    [Theory]
    [InlineData("MapSearch:Enabled", "false", "map.search_disabled")]
    [InlineData("MapSearch:Endpoint", "http://localhost/api/", "map.search_configuration_invalid")]
    [InlineData("MapSearch:Endpoint", "https://user:password@example.com/api/", "map.search_configuration_invalid")]
    [InlineData("MapSearch:Endpoint", "https://example.com/api/?token=example", "map.search_configuration_invalid")]
    public async Task Disabled_or_invalid_configuration_never_contacts_a_provider(string key, string value, string code)
    {
        var handler = new Handler(Response);
        using var client = new HttpClient(handler);
        using var service = Service(client, new Dictionary<string, string?> { [key] = value });
        Assert.Equal(code, (await Assert.ThrowsAsync<PlaceSearchException>(async () => await service.SearchAsync("广州", CancellationToken.None))).Code);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Invalid_queries_and_provider_failures_never_produce_synthetic_places()
    {
        var handler = new Handler("unavailable", HttpStatusCode.TooManyRequests);
        using var client = new HttpClient(handler);
        using var service = Service(client);
        var invalid = await Assert.ThrowsAsync<PlaceSearchException>(async () => await service.SearchAsync("x", CancellationToken.None));
        Assert.Equal(400, invalid.Status);
        Assert.Equal(0, handler.Calls);
        var failure = await Assert.ThrowsAsync<PlaceSearchException>(async () => await service.SearchAsync("广州", CancellationToken.None));
        Assert.Equal(429, failure.Status);
    }

    [Fact]
    public async Task Tenant_endpoint_returns_real_provider_results_and_permission_denial()
    {
        var handler = new Handler(Response);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddHttpClient("place-search").ConfigurePrimaryHttpMessageHandler(() => handler)));
        using var client = factory.CreateClient();
        var tenantResponse = await client.PostAsJsonAsync("/api/v1/tenants/", new { name = "地图搜索测试" });
        tenantResponse.EnsureSuccessStatusCode();
        var tenant = (await tenantResponse.Content.ReadFromJsonAsync<TenantResponse>())!;
        var path = $"/api/v1/map/places?tenantId={tenant.Id}&query=%E5%B9%BF%E5%B7%9E";
        var result = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("中央公园", result.GetProperty("items")[0].GetProperty("name").GetString());
        using var denied = factory.CreateClient();
        denied.DefaultRequestHeaders.Add("X-Actor-Id", "unassigned-map-user");
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync(path)).StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    private static PlaceSearchService Service(HttpClient client, Dictionary<string, string?>? settings = null) =>
        new(new ClientFactory(client), new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build(), TimeProvider.System);

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Uri? LastUri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; LastUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
