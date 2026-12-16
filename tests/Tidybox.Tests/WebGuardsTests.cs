namespace Tidybox.Tests;

public class WebGuardsTests
{
    private static readonly AppUrls Urls = new(5178);

    [Theory]
    [InlineData("GET", null, true)]
    [InlineData("HEAD", null, true)]
    [InlineData("POST", null, false)]
    [InlineData("POST", "", false)]
    [InlineData("POST", "null", false)]
    [InlineData("POST", "https://evil.example", false)]
    [InlineData("POST", "http://127.0.0.1:5179", false)]
    [InlineData("POST", "http://127.0.0.1:5178", true)]
    [InlineData("DELETE", "http://localhost:5178", true)]
    public void IsAllowedOrigin(string method, string? origin, bool expected) =>
        Assert.Equal(expected, WebGuards.IsAllowedOrigin(method, origin, Urls.AllowedOrigins));
}
