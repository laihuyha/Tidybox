using System.Net;

namespace Tidybox.Tests;

public sealed class HostFilteringTests
{
    private static async Task<HttpStatusCode> GetAsync(TidyboxApp app, string host)
    {
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        return (await client.GetAsync("/api/accounts")).StatusCode;
    }

    [Theory]
    [InlineData("127.0.0.1", HttpStatusCode.OK)]
    [InlineData("localhost", HttpStatusCode.OK)]
    [InlineData("evil.example", HttpStatusCode.BadRequest)]
    [InlineData("127.0.0.2", HttpStatusCode.BadRequest)]
    public async Task Default_host_allows_only_loopback_names(string host, HttpStatusCode expected)
    {
        using var app = new TidyboxApp();
        Assert.Equal(expected, await GetAsync(app, host));
    }

    [Theory]
    [InlineData("127.0.0.2", HttpStatusCode.OK)]
    [InlineData("localhost", HttpStatusCode.OK)]
    [InlineData("127.0.0.1", HttpStatusCode.BadRequest)]
    public async Task Configured_host_replaces_the_default(string host, HttpStatusCode expected)
    {
        using var app = new TidyboxApp(("Tidybox:Host", "127.0.0.2"));
        Assert.Equal(expected, await GetAsync(app, host));
    }
}
