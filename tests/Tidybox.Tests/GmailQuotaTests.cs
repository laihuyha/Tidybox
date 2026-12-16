using System.Net;
using Google;
using Google.Apis.Requests;
using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class GmailQuotaTests
{
    private readonly GmailQuota _quota = new(TimeSpan.Zero);
    private int _calls;

    [Fact]
    public async Task TooManyRequests_IsRetriedUntilGmailAnswers()
    {
        var result = await _quota.RunAsync(20, () => ++_calls < 3 ? throw Error(HttpStatusCode.TooManyRequests) : Task.FromResult(_calls), CancellationToken.None);

        Assert.Equal(3, result);
    }

    [Theory]
    [InlineData("rateLimitExceeded")]
    [InlineData("userRateLimitExceeded")]
    public async Task ForbiddenForRateLimit_IsRetried(string reason)
    {
        var result = await _quota.RunAsync(5, () => ++_calls < 2 ? throw Error(HttpStatusCode.Forbidden, reason) : Task.FromResult(_calls), CancellationToken.None);

        Assert.Equal(2, result);
    }

    [Fact]
    public async Task OtherForbidden_IsNotRetried()
    {
        await Assert.ThrowsAsync<GoogleApiException>(
            () => _quota.RunAsync<int>(5, () => { _calls++; throw Error(HttpStatusCode.Forbidden, "insufficientPermissions"); }, CancellationToken.None));

        Assert.Equal(1, _calls);
    }

    [Fact]
    public async Task RateLimit_GivesUpAfterFiveRetries()
    {
        await Assert.ThrowsAsync<GoogleApiException>(
            () => _quota.RunAsync<int>(1, () => { _calls++; throw Error(HttpStatusCode.TooManyRequests); }, CancellationToken.None));

        Assert.Equal(6, _calls);
    }

    private static GoogleApiException Error(HttpStatusCode status, string reason = "rateLimitExceeded") =>
        new("Gmail", "error")
        {
            HttpStatusCode = status,
            Error = new RequestError { Code = (int)status, Errors = [new SingleError { Reason = reason }] },
        };
}
