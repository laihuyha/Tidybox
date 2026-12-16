using Tidybox.Accounts;

namespace Tidybox.Tests;

public class GmailAuthTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("https://www.googleapis.com/auth/gmail.readonly", false)]
    [InlineData("openid https://www.googleapis.com/auth/gmail.modify email", true)]
    public void HasGmailScope(string? granted, bool expected) =>
        Assert.Equal(expected, GmailAuth.HasGmailScope(granted));
}
