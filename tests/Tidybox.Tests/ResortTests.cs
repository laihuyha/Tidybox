using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Data;
using Tidybox.Resort;
using Tidybox.Rules;
using Tidybox.Sync;
using static Tidybox.Tests.TestMail;

namespace Tidybox.Tests;

public sealed class ResortTests : IDisposable
{
    private const string AccountId = "acct-1";
    private const string Shop = "Shop <ads@shop.example>";

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeMailbox _mailbox = new();

    public ResortTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = AccountId, Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = Now });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private DateTime Now => _clock.Now.UtcDateTime;

    [Fact]
    public async Task Resort_FilesOldMailByTheRulesLeavesMailTheUserFiledAndClosesTheGap()
    {
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true });
        _mailbox.Added("new", Headers(Shop, dmarcPassFor: "shop.example"), "UNREAD");
        await SyncAsync();
        _mailbox.Old("old", Headers(Shop, dmarcPassFor: "shop.example"), Now.AddDays(-3), "UNREAD");
        _mailbox.Old("filed", Headers(Shop), Now.AddDays(-3), _mailbox.UserLabel("Hub/Công việc"));
        _mailbox.Old("friend", Headers("Friend <me@friend.example>"), Now.AddDays(-3));
        _mailbox.Old("ancient", Headers(Shop), Now.AddDays(-30));
        await SetGapAsync(Now.AddDays(-4), Now.AddDays(-2));
        var fetchedBefore = _mailbox.MetadataCalls;
        var jobId = await AddJobAsync(Now.AddDays(-7), Now);

        await RunAsync(jobId);
        await SyncAsync();

        var job = await JobAsync(jobId);
        Assert.Equal((ResortState.Done, 5, 3), (job.State, job.Scanned, job.Imported));
        Assert.Equal(4, _mailbox.MetadataCalls - fetchedBefore);
        var match = Assert.Single(Resorter.MatchesOf(job));
        Assert.Equal(junk.Id, match.RuleId);
        Assert.Equal([await IdOfAsync("old")], match.MessageIds);
        Assert.Single(_mailbox.BatchModifications);
        Assert.NotNull((await AccountAsync()).GapFromUtc);

        var outcome = await ApplyAsync(jobId);

        Assert.Equal((1, 0), (outcome.Applied, outcome.Skipped));
        var change = _mailbox.BatchModifications[^1];
        Assert.Equal((["old"], [_mailbox.UserLabel("Hub/Rác/Khác")], ["UNREAD"]), (change.Ids, change.Add, change.Remove), TupleOfArrays);
        await using var db = _db.Create();
        var filedId = await IdOfAsync("filed");
        var filed = await db.Classifications.SingleAsync(c => c.MessageId == filedId);
        Assert.Equal((Categories.Work, ClassificationSource.User), (filed.Category, filed.Source));
        Assert.Null((await db.Accounts.SingleAsync()).GapFromUtc);
    }

    [Fact]
    public async Task Resort_StoppedHalfway_CarriesOnFromTheSavedPageWithoutFetchingAgain()
    {
        _mailbox.PageSize = 2;
        for (var i = 1; i <= 5; i++) _mailbox.Old($"old{i}", Headers(Shop), Now.AddDays(-1));
        _mailbox.FailListAt = "2";
        var jobId = await AddJobAsync(Now.AddDays(-7), Now);

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(jobId));
        var stopped = await JobAsync(jobId);
        Assert.Equal((ResortState.Running, "2", 2, 2), (stopped.State, stopped.PageToken, stopped.Scanned, stopped.Imported));

        await RunAsync(jobId);

        var done = await JobAsync(jobId);
        Assert.Equal((ResortState.Done, 5, 5), (done.State, done.Scanned, done.Imported));
        Assert.Equal(5, _mailbox.MetadataCalls);
        Assert.Single(_mailbox.Queries.Distinct());
    }

    [Fact]
    public async Task Resort_StoppedMidPage_CountsEveryMessageItStored()
    {
        for (var i = 1; i <= 3; i++) _mailbox.Old($"old{i}", Headers(Shop), Now.AddDays(-1));
        _mailbox.FailOnMessage = "old2";
        var jobId = await AddJobAsync(Now.AddDays(-7), Now);

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(jobId));
        Assert.Equal(1, (await JobAsync(jobId)).Imported);
        _mailbox.FailOnMessage = null;
        await RunAsync(jobId);

        var done = await JobAsync(jobId);
        Assert.Equal((ResortState.Done, 3, 3), (done.State, done.Scanned, done.Imported));
    }

    [Fact]
    public async Task Resort_CancelledWhileRunning_StopsAndOffersNothingToApply()
    {
        await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk });
        _mailbox.PageSize = 2;
        for (var i = 1; i <= 5; i++) _mailbox.Old($"old{i}", Headers(Shop), Now.AddDays(-1));
        var jobId = await AddJobAsync(Now.AddDays(-7), Now);
        _mailbox.BeforeList = token => { if (token == "2") Cancel(jobId); };

        await RunAsync(jobId);

        var job = await JobAsync(jobId);
        Assert.Equal((ResortState.Cancelled, 2), (job.State, job.Imported));
        Assert.Empty(Resorter.MatchesOf(job));
    }

    [Fact]
    public async Task Apply_LeavesOutMailThatARuleAddedSinceTheScanNowFilesElsewhere()
    {
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk });
        _mailbox.Old("ad", Headers(Shop, "Khuyến mãi"), Now.AddDays(-1));
        _mailbox.Old("news", Headers(Shop, "Bản tin tuần"), Now.AddDays(-1));
        var jobId = await AddJobAsync(Now.AddDays(-7), Now);
        await RunAsync(jobId);
        await using (var db = _db.Create())
        {
            await db.Rules.Where(r => r.Id == junk.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Priority, 1));
            db.Rules.Add(new Rule { Name = "Bản tin", Enabled = true, Priority = 0, SubjectContains = "bản tin", Category = Categories.Newsletters });
            await db.SaveChangesAsync();
        }

        var outcome = await ApplyAsync(jobId);

        Assert.Equal((1, 1), (outcome.Applied, outcome.Skipped));
        Assert.Equal(["ad"], Assert.Single(_mailbox.BatchModifications).Ids);
    }

    [Fact]
    public void Query_UsesSecondsAndLeavesOutSentMailAndDrafts()
    {
        var to = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal("after:1796083199 before:1796688001 -in:sent -in:draft",
            Resorter.QueryFor(new ResortJob { AccountId = AccountId, FromUtc = to.AddDays(-7), ToUtc = to }));
        Assert.Equal("before:1796688001 -in:sent -in:draft", Resorter.QueryFor(new ResortJob { AccountId = AccountId, ToUtc = to }));
    }

    private async Task SyncAsync()
    {
        await using var db = _db.Create();
        var account = await db.Accounts.SingleAsync();
        await AccountSync.RunAsync(db, account, _mailbox, new ClaudeLoginOptions(null, ClaudeLoginOptions.DefaultLabel), RuleOptions.Default,
            false, _clock, NullLogger.Instance, CancellationToken.None);
    }

    private async Task<Rule> AddRuleAsync(Rule rule)
    {
        await using var db = _db.Create();
        rule.Priority = await db.Rules.CountAsync();
        db.Rules.Add(rule);
        await db.SaveChangesAsync();
        return rule;
    }

    private async Task SetGapAsync(DateTime from, DateTime to)
    {
        await using var db = _db.Create();
        var account = await db.Accounts.SingleAsync();
        (account.GapFromUtc, account.GapToUtc) = (from, to);
        await db.SaveChangesAsync();
    }

    private async Task<Account> AccountAsync()
    {
        await using var db = _db.Create();
        return await db.Accounts.AsNoTracking().SingleAsync();
    }

    private async Task<long> IdOfAsync(string gmailId)
    {
        await using var db = _db.Create();
        return await db.Messages.Where(m => m.GmailId == gmailId).Select(m => m.Id).SingleAsync();
    }

    private async Task<int> AddJobAsync(DateTime? from, DateTime to)
    {
        await using var db = _db.Create();
        var job = new ResortJob { AccountId = AccountId, FromUtc = from, ToUtc = to, State = ResortState.Queued, CreatedAtUtc = Now };
        db.ResortJobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    private void Cancel(int id)
    {
        using var db = _db.Create();
        db.ResortJobs.Where(j => j.Id == id).ExecuteUpdate(s => s.SetProperty(j => j.State, ResortState.Cancelled));
    }

    private async Task<ResortJob> JobAsync(int id)
    {
        await using var db = _db.Create();
        return await db.ResortJobs.AsNoTracking().SingleAsync(j => j.Id == id);
    }

    private async Task RunAsync(int id)
    {
        await using var db = _db.Create();
        var job = await db.ResortJobs.SingleAsync(j => j.Id == id);
        await Resorter.RunAsync(db, job, _mailbox, RuleOptions.Default, _clock, NullLogger.Instance, CancellationToken.None);
    }

    private async Task<ApplyOutcome> ApplyAsync(int id)
    {
        await using var db = _db.Create();
        var job = await db.ResortJobs.SingleAsync(j => j.Id == id);
        return await Resorter.ApplyAsync(db, job, _mailbox, RuleOptions.Default, Now, NullLogger.Instance, CancellationToken.None);
    }
}
