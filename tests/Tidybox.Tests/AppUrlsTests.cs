using System.Net;
using Microsoft.Extensions.Configuration;

namespace Tidybox.Tests;

public class AppUrlsTests
{
    [Fact]
    public void Defaults_to_127_0_0_1_and_5178()
    {
        var urls = new AppUrls(AppUrls.DefaultPort);

        Assert.Equal("http://127.0.0.1:5178", urls.Origin);
        Assert.Equal("http://127.0.0.1:5178/oauth/callback", urls.OAuthRedirect);
        Assert.Equal(["127.0.0.1", "localhost"], urls.AllowedHosts);
        Assert.Equal(IPAddress.Loopback, urls.Address);
    }

    [Fact]
    public void Another_loopback_ip_drives_origin_redirect_and_allowed_hosts()
    {
        var urls = new AppUrls(5200, "127.0.0.2");

        Assert.Equal("http://127.0.0.2:5200", urls.Origin);
        Assert.Equal("http://127.0.0.2:5200/oauth/callback", urls.OAuthRedirect);
        Assert.Equal(["127.0.0.2", "localhost"], urls.AllowedHosts);
        Assert.Contains("http://127.0.0.2:5200", urls.AllowedOrigins);
        Assert.DoesNotContain("http://127.0.0.1:5200", urls.AllowedOrigins);
    }

    [Theory]
    [InlineData("192.168.1.10")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("localhost")]
    [InlineData("not-an-ip")]
    public void Refuses_anything_but_ipv4_loopback(string host) =>
        Assert.Throws<InvalidOperationException>(() => new AppUrls(5178, host));

    [Fact]
    public void FromConfig_reads_host_and_port_and_falls_back_to_defaults()
    {
        var set = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Tidybox:Host"] = "127.0.0.2", ["Tidybox:Port"] = "5200" })
            .Build();
        var unset = new ConfigurationBuilder().Build();

        Assert.Equal("http://127.0.0.2:5200", AppUrls.FromConfig(set).Origin);
        Assert.Equal("http://127.0.0.1:5178", AppUrls.FromConfig(unset).Origin);
    }
}
