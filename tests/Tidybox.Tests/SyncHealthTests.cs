using System.Net;
using Google;
using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class SyncHealthTests
{
    private readonly ManualClock _clock = new();
    private readonly SyncHealth _health;

    public SyncHealthTests() => _health = new SyncHealth(_clock);

    [Theory]
    [InlineData(1, 15)]
    [InlineData(2, 30)]
    [InlineData(3, 60)]
    [InlineData(6, 480)]
    [InlineData(7, 600)]
    [InlineData(50, 600)]
    public void Wait_DoublesUpToTenMinutes(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), SyncHealth.WaitAfter(failures));

    [Fact]
    public void FailingAccount_WaitsItsTurn_OthersDoNot()
    {
        _health.Failed("a", new HttpRequestException("down"));
        _health.Failed("a", new HttpRequestException("down"));

        Assert.False(_health.ShouldTry("a"));
        Assert.True(_health.ShouldTry("b"));
        _clock.Now += TimeSpan.FromSeconds(30);
        Assert.True(_health.ShouldTry("a"));
    }

    [Fact]
    public void Success_ClearsTheProblem()
    {
        _health.Failed("a", new InvalidOperationException("bug"));
        Assert.Equal("Tidybox gặp lỗi khi đồng bộ, xem log.", _health.ProblemOf("a")?.Reason);

        _health.Succeeded("a");

        Assert.Null(_health.ProblemOf("a"));
        Assert.True(_health.ShouldTry("a"));
    }

    [Fact]
    public void GmailError_KeepsTheStatusAndReason()
    {
        var problem = _health.Failed("a", new GoogleApiException("Gmail", "error")
        {
            HttpStatusCode = HttpStatusCode.Forbidden,
            Error = new Google.Apis.Requests.RequestError { Errors = [new Google.Apis.Requests.SingleError { Reason = "insufficientPermissions" }] },
        });

        Assert.Equal((1, "Gmail báo lỗi 403 insufficientPermissions"), (problem.Failures, problem.Reason));
    }
}
