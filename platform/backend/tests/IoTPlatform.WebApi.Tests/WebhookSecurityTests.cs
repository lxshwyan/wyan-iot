using System.Net;
using IoTPlatform.WebApi;
using Xunit;

namespace IoTPlatform.WebApi.Tests;

public sealed class WebhookSecurityTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    public void Webhook_connection_rejects_non_public_addresses(string value) =>
        Assert.True(HttpWebhookTransport.IsForbidden(IPAddress.Parse(value)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("2606:4700:4700::1111")]
    public void Webhook_connection_allows_public_addresses(string value) =>
        Assert.False(HttpWebhookTransport.IsForbidden(IPAddress.Parse(value)));
}
