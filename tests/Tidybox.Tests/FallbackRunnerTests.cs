using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Tests;

public sealed class FallbackRunnerTests : IDisposable
{
    private const string LoggedOut = """{"type":"result","is_error":true,"result":"Not logged in · Please run /login"}""";
    private const string LimitHit = """{"type":"result","is_error":true,"result":"Claude usage limit reached"}""";

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeClaude _first = new();
    private readonly FakeClaude _second = new() { Name = "Second", Version = "second 1.0" };
    private readonly FallbackRunner _runner;

    public FallbackRunnerTests()
    {
        _runner = new FallbackRunner([_first, _second], _clock, NullLogger<FallbackRunner>.Instance);
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = "acct-1", Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = Now });
        db.AiStates.Single().Enabled = true;
        for (var i = 0; i < 2; i++)
        {
            var message = new Message
            {
                AccountId = "acct-1", GmailId = $"g{i}", LabelIdsJson = """["INBOX"]""", IsInbound = true, Subject = $"subject {i}",
                FromAddress = $"news{i}@sender.example", FromDomain = "sender.example", State = MessageState.New,
            };
            db.Messages.Add(message);
            db.SaveChanges();
            AiQueue.Add(db, message, AiPriority.New, Now.AddHours(-1));
        }
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private DateTime Now => _clock.Now.UtcDateTime;

    private async Task<bool> TickAsync()
    {
        await using var db = _db.Create();
        return await AiRunner.TickAsync(db, _runner, AiOptions.Default, RuleEngine.DefaultPaymentKeywords, new AiActivity(), _clock,
            NullLogger.Instance, CancellationToken.None);
    }

    private async Task RunUntilIdleAsync()
    {
        for (var i = 0; i < 10 && await TickAsync(); i++) { }
    }

    [Theory]
    [InlineData(LoggedOut)]
    [InlineData(LimitHit)]
    public async Task AFailedLoginOrPlan_HandsTheMailToTheNextAi_AfterItsOwnSafetyCheck(string answer)
    {
        _first.ClassifyStdout = answer;

        await RunUntilIdleAsync();

        await using var db = _db.Create();
        Assert.Equal((1, 1), (_first.ClassifyCalls, _second.ClassifyCalls));
        Assert.Contains("stream-json", _second.Calls[0].Args);
        Assert.Equal("second 1.0", db.AiStates.Single().GatePassedVersion);
        Assert.Null(db.AiStates.Single().PausedUntilUtc);
        Assert.All(await db.AiJobs.ToListAsync(), j => Assert.Equal((AiJobState.NeedsReview, 0), (j.State, j.Attempts)));
    }

    [Fact]
    public async Task AnAiThatFailsItsSafetyCheck_NeverSeesMail_AndTheNextOneWorks()
    {
        _first.GateStdout = FakeClaude.Gate("""["Bash"]""", "[]", "none");

        await RunUntilIdleAsync();

        await using var db = _db.Create();
        Assert.Equal((0, 1), (_first.ClassifyCalls, _second.ClassifyCalls));
        Assert.True(db.AiStates.Single().Enabled);
    }

    [Fact]
    public async Task WhenEveryAiFails_TheAiPausesAsItDoesWithClaudeAlone()
    {
        (_first.ClassifyStdout, _second.ClassifyStdout) = (LimitHit, LimitHit);

        await RunUntilIdleAsync();

        await using var db = _db.Create();
        Assert.Equal((1, 1), (_first.ClassifyCalls, _second.ClassifyCalls));
        Assert.Equal(Now.AddHours(1), db.AiStates.Single().PausedUntilUtc);
        Assert.All(await db.AiJobs.ToListAsync(), j => Assert.Equal(AiJobState.Queued, j.State));
    }

    [Fact]
    public async Task ABatchGoesOnlyToTheAiCheckedForIt_EvenIfAnotherTakesOverMeanwhile()
    {
        await TickAsync();
        await using var db = _db.Create();
        var (_, batch) = await AiRunner.ClaimAsync(db, _runner, AiOptions.Default, new AiActivity(), 0, _clock, NullLogger.Instance, CancellationToken.None);
        _runner.Report(_first, AiRunOutcome.LimitHit);

        await AiRunner.ClassifyAsync(db, _runner, AiOptions.Default, RuleEngine.DefaultPaymentKeywords, batch!, new AiActivity(), _clock,
            NullLogger.Instance, CancellationToken.None);

        Assert.Equal((1, 0), (_first.ClassifyCalls, _second.Calls.Count));
    }

    [Fact]
    public void TheFirstAi_GetsItsPlaceBackAfterAnHour()
    {
        Assert.True(_runner.Report(_first, AiRunOutcome.NotLoggedIn));
        Assert.Same(_second, _runner.Current);

        _clock.Now += TimeSpan.FromHours(1);

        Assert.Same(_first, _runner.Current);
    }

    [Fact]
    public void SlowOrGarbledAnswers_HandOverOnlyAfterThreeInARow()
    {
        Assert.False(_runner.Report(_first, AiRunOutcome.Timeout));
        Assert.False(_runner.Report(_first, AiRunOutcome.BatchError));
        Assert.False(_runner.Report(_first, AiRunOutcome.Ok));
        Assert.False(_runner.Report(_first, AiRunOutcome.Timeout));
        Assert.False(_runner.Report(_first, AiRunOutcome.Timeout));
        Assert.Same(_first, _runner.Current);

        Assert.True(_runner.Report(_first, AiRunOutcome.Timeout));
        Assert.Same(_second, _runner.Current);
    }

    [Fact]
    public void AnAiThatIsNotInstalled_IsPassedOver()
    {
        _first.ExecutablePath = null;

        Assert.Same(_second, _runner.Current);
    }

    [Fact]
    public void TheOrderThePersonSets_DecidesWhoWorks_AndAnAiLeftOutIsNeverUsed()
    {
        Assert.True(_runner.SetOrder(["Second", "Claude"]));
        Assert.Same(_second, _runner.Current);
        Assert.Equal(["Second", "Claude"], _runner.Providers().Select(p => p.Name));

        Assert.True(_runner.SetOrder(["Claude"]));
        Assert.False(_runner.Report(_first, AiRunOutcome.LimitHit));
        Assert.Same(_first, _runner.Current);
        Assert.Equal([("Claude", true), ("Second", false)], _runner.Providers().Select(p => (p.Name, p.On)));

        Assert.False(_runner.SetOrder(["Nobody"]));
        Assert.Same(_first, _runner.Current);
    }
}
