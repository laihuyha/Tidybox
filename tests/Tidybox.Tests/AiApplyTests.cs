using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Actions;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;
using static Tidybox.Tests.TestMail;

namespace Tidybox.Tests;

public sealed class AiApplyTests : IDisposable
{
    private const string AccountId = "acct-1";

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeMailbox _mailbox = new();

    public AiApplyTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = AccountId, Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = _clock.Now.UtcDateTime });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private DateTime Now => _clock.Now.UtcDateTime;

    [Fact]
    public async Task Backfill_ThenApply_LabelsOnlySureMailAndUndoPutsItBack()
    {
        _mailbox.Added("bill", Headers("Power <billing@power.example>"), "UNREAD");
        _mailbox.Added("paid", Headers("Shop <ads@shop.example>", "Xac nhan thanh toan"), "UNREAD");
        _mailbox.Added("unsure", Headers("News <news@news.example>"), "UNREAD");
        _mailbox.Added("ruled", Headers("Bank <alert@bank.example>"), "UNREAD");
        await SyncAsync();
        await using (var db = _db.Create())
        {
            db.Rules.Add(new Rule { Name = "Bảo mật", Enabled = true, DomainPattern = "bank.example", Category = Categories.Security });
            await db.SaveChangesAsync();
            Assert.Equal(3, await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None));
            await DecideAsync(db, "bill", Categories.Bills, 0.9);
            await DecideAsync(db, "paid", Categories.Junk, 0.95);
            await DecideAsync(db, "unsure", Categories.Newsletters, 0.5);
        }

        ApplyOutcome outcome;
        await using (var db = _db.Create())
            outcome = await AiApply.ApplyAsync(db, AccountId, _mailbox, 0.8, AiOptions.Default, RuleOptions.Default.PaymentKeywords, Now,
                NullLogger.Instance, CancellationToken.None);

        Assert.Equal((1, 1), (outcome.Applied, outcome.Skipped));
        var change = Assert.Single(_mailbox.BatchModifications);
        await using (var db = _db.Create())
        {
            var log = await db.ActionLogs.SingleAsync();
            Assert.Equal((["bill"], [_mailbox.UserLabel(log.LabelPath!)], []), (change.Ids, change.Add, change.Remove), TupleOfArrays);
            Assert.Equal((ActionReasons.Ai, (int?)null), (log.Reason, log.RuleId));
            var classification = await db.Classifications.SingleAsync();
            Assert.Equal((Categories.Bills, ClassificationSource.Ai, (double?)0.9), (classification.Category, classification.Source, classification.Confidence));
            Assert.True(ActionUndo.CanUndo(log, Now));
            Assert.Equal((1, 0), await UndoAsync(db, log));
        }

        await using (var db = _db.Create())
        {
            var classification = await db.Classifications.SingleAsync();
            Assert.Equal(((string?)null, ClassificationSource.User), (classification.Category, classification.Source));
        }
    }

    [Fact]
    public async Task Backfill_ForOneResort_KeepsToItsAccountAndDates()
    {
        _mailbox.Added("a", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("b", Headers("News <news@news.example>"));
        await SyncAsync();
        await using var db = _db.Create();
        var date = (await db.Messages.FirstAsync()).InternalDateUtc!.Value;
        async Task<int> CountAsync(AiScope scope) =>
            (await AiApply.BackfillCandidatesAsync(db, AiOptions.Default, RuleOptions.Default, scope, CancellationToken.None)).Count;

        Assert.Equal(2, await CountAsync(new AiScope(AccountId, null, date.AddSeconds(1))));
        Assert.Equal(0, await CountAsync(new AiScope(AccountId, null, date)));
        Assert.Equal(0, await CountAsync(new AiScope(AccountId, date.AddSeconds(1), date.AddDays(1))));
        Assert.Equal(0, await CountAsync(new AiScope("someone-else", null, date.AddDays(1))));
    }

    [Fact]
    public async Task ClaudeLoginMail_IsFiledByTheAiEvenWhereARuleWouldMatch()
    {
        _mailbox.Added("login", Headers("Claude <no-reply@mail.anthropic.com>", "Your secure link to Claude is here | 2026-12-09 14:00:13", "mail.anthropic.com"), "UNREAD");
        await SyncAsync();
        await using (var db = _db.Create())
        {
            db.Rules.Add(new Rule { Name = "Claude", Enabled = true, SubjectContains = "secure link", Category = Categories.Junk });
            await db.SaveChangesAsync();
            Assert.Equal(1, await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None));
            await DecideAsync(db, "login", Categories.Security, 0.9);
        }

        await using (var db = _db.Create())
        {
            var outcome = await AiApply.ApplyAsync(db, AccountId, _mailbox, 0.8, AiOptions.Default, RuleOptions.Default.PaymentKeywords, Now,
                NullLogger.Instance, CancellationToken.None);
            Assert.Equal((1, 0), (outcome.Applied, outcome.Skipped));
        }
    }

    [Fact]
    public async Task Review_LabelsTheChosenGroupAsTheUsersChoiceAndCountsWhetherTheAiWasRight()
    {
        _mailbox.Added("a", Headers("News <news@news.example>"), "UNREAD");
        _mailbox.Added("b", Headers("Shop <ads@shop.example>"), "UNREAD");
        _mailbox.Added("c", Headers("Friend <me@friend.example>"), "UNREAD");
        await SyncAsync();
        long a, b, c;
        await using (var db = _db.Create())
        {
            await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None);
            a = await DecideAsync(db, "a", Categories.Newsletters, 0.6);
            b = await DecideAsync(db, "b", Categories.Newsletters, 0.6);
            c = await DecideAsync(db, "c", Categories.Other, 0.3);
        }

        await using (var db = _db.Create())
        {
            var outcome = await AiApply.ReviewAsync(db, AccountId, _mailbox,
                [new ReviewPick(a, Categories.Newsletters), new ReviewPick(b, Categories.Promotions)], Now, NullLogger.Instance, CancellationToken.None);
            Assert.Equal((2, 0), (outcome.Applied, outcome.Skipped));
            Assert.Equal(1, await AiApply.SkipAsync(db, [c], Now, CancellationToken.None));
        }

        await using (var db = _db.Create())
        {
            var jobs = await db.AiJobs.OrderBy(j => j.Id).ToListAsync();
            Assert.All(jobs, j => Assert.Equal((AiJobState.Done, (DateTime?)Now), (j.State, j.ReviewedAtUtc)));
            Assert.Equal([Categories.Newsletters, Categories.Promotions, null], jobs.Select(j => j.ReviewedCategory));
            Assert.All(await db.Classifications.ToListAsync(), c => Assert.Equal(ClassificationSource.User, c.Source));
            Assert.Equal(MessageState.Skipped, (await db.Messages.SingleAsync(m => m.GmailId == "c")).State);
            var logs = await db.ActionLogs.ToListAsync();
            Assert.All(logs, l => Assert.Equal(ActionReasons.Review, l.Reason));
            var promo = logs.Single(l => l.LabelPath!.Contains(Categories.Promotions));
            Assert.Equal((1, 0), await UndoAsync(db, promo));
        }
    }

    [Fact]
    public async Task Sync_LabelsWhatTheAiWasSureOfOnlyWhileAutoLabelIsOn()
    {
        _mailbox.Added("sure", Headers("Power <billing@power.example>"), "UNREAD");
        await SyncAsync();
        await using (var db = _db.Create())
        {
            await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None);
            await DecideAsync(db, "sure", Categories.Bills, 0.9, AiJobState.Ready);
        }

        await SyncAsync(RuleOptions.Default with { Ai = AiOptions.Default });

        await using var check = _db.Create();
        Assert.Equal(AiJobState.Done, (await check.AiJobs.SingleAsync()).State);
        Assert.Equal((ActionReasons.Ai, Categories.Bills), ((await check.ActionLogs.SingleAsync()).Reason, (await check.Classifications.SingleAsync()).Category));
    }

    [Fact]
    public async Task Rerun_QueuesOnlyWhatTheAiFiledAndANewAnswerSwapsItsLabel()
    {
        _mailbox.Added("news", Headers("News <n@news.example>", "Tin tuần"), "UNREAD");
        _mailbox.Added("bank", Headers("Bank <alert@bank.example>"), "UNREAD");
        await SyncAsync();
        await using (var db = _db.Create())
        {
            await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None);
            await DecideAsync(db, "news", Categories.Newsletters, 0.9, AiJobState.Ready);
            await DecideAsync(db, "bank", Categories.Bills, 0.9, AiJobState.Ready);
            await AiApply.ApplyAsync(db, AccountId, _mailbox, 0.8, AiOptions.Default, RuleOptions.Default.PaymentKeywords, Now, NullLogger.Instance, CancellationToken.None);
        }
        await using (var db = _db.Create())
        {
            var bank = await db.Classifications.Join(db.Messages.Where(m => m.GmailId == "bank"), c => c.MessageId, m => m.Id, (c, _) => c).SingleAsync();
            bank.Source = ClassificationSource.Rule;
            await db.SaveChangesAsync();
            Assert.Equal(1, await AiApply.RerunAsync(db, [AccountId], RuleOptions.Default, Now, CancellationToken.None));
            await DecideAsync(db, "news", Categories.Promotions, 0.9);
        }

        var removed = new HashSet<string>();
        await using (var db = _db.Create())
            Assert.Equal(1, (await AiApply.ApplyAsync(db, AccountId, _mailbox, 0.8, AiOptions.Default, RuleOptions.Default.PaymentKeywords, Now,
                NullLogger.Instance, CancellationToken.None, removed: removed)).Applied);

        var newsletters = _mailbox.UserLabel($"{Categories.Root}/{Categories.Newsletters}/{Categories.Other}");
        var swap = _mailbox.BatchModifications[^1];
        Assert.Equal((["news"], [_mailbox.UserLabel($"{Categories.Root}/{Categories.Promotions}/{Categories.Other}")], [newsletters]), (swap.Ids, swap.Add, swap.Remove), TupleOfArrays);
        Assert.Equal([newsletters], removed);
        await using var check = _db.Create();
        Assert.Equal(Categories.Promotions, (await check.Classifications.Join(check.Messages.Where(m => m.GmailId == "news"), c => c.MessageId, m => m.Id, (c, _) => c).SingleAsync()).Category);
    }

    [Fact]
    public async Task Coverage_CountsEveryUnlabelledMailOnceAndNamesMailNeverStored()
    {
        _mailbox.Added("a", Headers("News <news@news.example>"), "UNREAD");
        _mailbox.Added("b", Headers("Shop <ads@shop.example>"));
        await SyncAsync();
        _mailbox.Old("old", Headers("Old <old@old.example>"), FakeMailbox.ReceivedAt.AddYears(-1));

        await using var db = _db.Create();
        var report = await Tidybox.Accounts.Coverage.MeasureAsync(db, await db.Accounts.SingleAsync(), _mailbox, AiOptions.Default, CancellationToken.None);

        Assert.Equal(3, report.Causes.Values.Sum());
        Assert.Equal(1, report.Causes[Tidybox.Accounts.Coverage.NotStored]);
    }

    private static async Task<long> DecideAsync(
        TidyboxDb db, string gmailId, string category, double confidence, AiJobState state = AiJobState.NeedsReview)
    {
        var job = await db.AiJobs.Join(db.Messages.Where(m => m.GmailId == gmailId), j => j.MessageId, m => m.Id, (j, _) => j).SingleAsync();
        (job.State, job.Category, job.Confidence, job.Action) = (state, category, confidence, "none");
        await db.SaveChangesAsync();
        return job.Id;
    }

    private async Task<(int, int)> UndoAsync(TidyboxDb db, ActionLog log)
    {
        var undo = await ActionUndo.UndoAsync(db, log, _mailbox, Now, CancellationToken.None);
        return (undo.Undone, undo.Skipped);
    }

    [Fact]
    public async Task GmailRefusingTheLabel_SendsTheJobToReview_SoTheSyncRoundStopsResendingIt()
    {
        _mailbox.Added("gone", Headers("Power <billing@power.example>"));
        await SyncAsync();
        await using (var db = _db.Create())
        {
            Assert.Equal(1, await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None));
            var job = await db.AiJobs.SingleAsync();
            (job.State, job.Category, job.Confidence, job.Action) = (AiJobState.Ready, Categories.Bills, 0.9, "none");
            await db.SaveChangesAsync();
        }
        _mailbox.FailBatchOn = "gone";
        _mailbox.BatchFailure = new Google.GoogleApiException("Gmail", "Not Found") { HttpStatusCode = System.Net.HttpStatusCode.NotFound };

        ApplyOutcome outcome;
        await using (var db = _db.Create())
            outcome = await AiApply.ApplyAsync(db, AccountId, _mailbox, 0.8, AiOptions.Default, RuleOptions.Default.PaymentKeywords, Now,
                NullLogger.Instance, CancellationToken.None, readyOnly: true);

        Assert.Equal((0, 1), (outcome.Applied, outcome.Skipped));
        await using var check = _db.Create();
        var after = await check.AiJobs.SingleAsync();
        Assert.Equal((AiJobState.NeedsReview, AiApply.GmailRefused), (after.State, after.Error));
        Assert.Empty(await check.ActionLogs.ToListAsync());
    }

    private async Task SyncAsync(RuleOptions? rules = null)
    {
        await using var db = _db.Create();
        var account = await db.Accounts.SingleAsync();
        await AccountSync.RunAsync(db, account, _mailbox, new ClaudeLoginOptions(null, ClaudeLoginOptions.DefaultLabel), rules ?? RuleOptions.Default,
            false, _clock, NullLogger.Instance, CancellationToken.None);
    }
}
