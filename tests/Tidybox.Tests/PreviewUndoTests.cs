using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Actions;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;
using static Tidybox.Tests.TestMail;

namespace Tidybox.Tests;

public sealed class PreviewUndoTests : IDisposable
{
    private const string AccountId = "acct-1";

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeMailbox _mailbox = new();

    public PreviewUndoTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = AccountId, Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = _clock.Now.UtcDateTime });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private DateTime Now => _clock.Now.UtcDateTime;

    [Fact]
    public async Task Apply_ChangesExactlyTheMailThePreviewCounted()
    {
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>", dmarcPassFor: "shop.example"), "UNREAD");
        _mailbox.Added("m2", Headers("Friend <me@friend.example>"), "UNREAD");
        await SyncAsync();
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = false, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true });

        var preview = await PreviewAsync(junk);
        var outcome = await ApplyAsync(preview.Id, junk);

        Assert.Equal((1, 1, 0), (preview.Total, outcome.Applied, outcome.Skipped));
        Assert.Equal(1, preview.ByAccount[AccountId]);
        var change = Assert.Single(_mailbox.BatchModifications);
        Assert.Equal((["m1"], [_mailbox.UserLabel("Hub/Rác/Khác")], ["UNREAD"]), (change.Ids, change.Add, change.Remove), TupleOfArrays);
        await using var db = _db.Create();
        var log = await db.ActionLogs.SingleAsync();
        Assert.Equal((ActionReasons.Preview, junk.Id, "Hub/Rác/Khác"), (log.Reason, log.RuleId, log.LabelPath));
        Assert.Equal(MessageState.Ruled, (await db.Messages.SingleAsync(m => m.GmailId == "m1")).State);
    }

    [Fact]
    public async Task Preview_LeavesOutMailFiledByHandPaymentMailAndMailAlreadyThere()
    {
        _mailbox.Added("plain", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("paid", Headers("Shop <ads@shop.example>", "Xac nhan thanh toan"));
        _mailbox.Added("filed", Headers("Shop <ads@shop.example>"), _mailbox.UserLabel("Hub/Công việc"));
        await SyncAsync();
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk });
        _mailbox.Added("new", Headers("Shop <ads@shop.example>"));
        await SyncAsync();

        Assert.Equal(1, (await PreviewAsync(junk)).Total);
    }

    [Fact]
    public async Task UndoOfAnApply_PutsBackTheOldCategoryLabelAndUnreadAndIsNotReapplied()
    {
        await AddRuleAsync(new Rule { Name = "Quảng cáo", Enabled = true, DomainPattern = "shop.example", Category = Categories.Promotions });
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>", dmarcPassFor: "shop.example"), "UNREAD");
        await SyncAsync();
        var promo = _mailbox.UserLabel("Hub/Quảng cáo/Khác");
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = false, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true });
        await ApplyAsync((await PreviewAsync(junk)).Id, junk);
        var junkLabel = _mailbox.UserLabel("Hub/Rác/Khác");
        var apply = _mailbox.BatchModifications[^1];
        Assert.Equal((["m1"], [junkLabel], ["UNREAD", promo]), (apply.Ids, apply.Add, apply.Remove), TupleOfArrays);

        var outcome = await UndoAsync(ActionReasons.Preview);
        await SyncAsync();

        Assert.Equal((1, 0), (outcome.Undone, outcome.Skipped));
        var undo = _mailbox.BatchModifications[^1];
        Assert.Equal((["m1"], ["UNREAD", promo], [junkLabel]), (undo.Ids, undo.Add, undo.Remove), TupleOfArrays);
        Assert.Equal(3, _mailbox.BatchModifications.Count);
        await using var db = _db.Create();
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal((Categories.Promotions, "Hub/Quảng cáo/Khác", ClassificationSource.User), (classification.Category, classification.LabelPath, classification.Source));
        Assert.NotNull((await db.ActionLogs.SingleAsync(l => l.Reason == ActionReasons.Preview)).UndoneAtUtc);
        Assert.Equal(0, (await PreviewAsync(junk)).Total);
    }

    [Fact]
    public async Task Undo_LeavesMailTheUserMovedSince()
    {
        await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true });
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"), "UNREAD");
        await SyncAsync();
        _mailbox.LabelsChanged("m1", added: [_mailbox.UserLabel("Hub/Công việc")], removed: []);
        await SyncAsync();
        var changes = _mailbox.BatchModifications.Count;

        var outcome = await UndoAsync(ActionReasons.Rule);

        Assert.Equal((0, 1), (outcome.Undone, outcome.Skipped));
        Assert.Equal(changes, _mailbox.BatchModifications.Count);
        await using var db = _db.Create();
        Assert.Equal(Categories.Work, (await db.Classifications.SingleAsync()).Category);
    }

    [Fact]
    public async Task UndoOfAChangeThatNeverLanded_LeavesTheMailAsItWasAndStopsTheRetry()
    {
        await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true });
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"), "UNREAD");
        _mailbox.FailBatchOn = "m1";
        await Assert.ThrowsAsync<HttpRequestException>(() => SyncAsync());
        _mailbox.FailBatchOn = null;

        var outcome = await UndoAsync(ActionReasons.Rule);
        await SyncAsync();

        Assert.Equal(1, outcome.Undone);
        Assert.Single(_mailbox.BatchModifications);
        await using var db = _db.Create();
        var message = await db.Messages.SingleAsync();
        Assert.Equal(MessageState.Skipped, message.State);
        Assert.Equal(["INBOX", "UNREAD"], System.Text.Json.JsonSerializer.Deserialize<string[]>(message.LabelIdsJson)!.Order());
    }

    [Fact]
    public async Task ApplyThatFailsMidway_LeavesTheMailUnfiledSoApplyingAgainWorks()
    {
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("m2", Headers("Shop <ads@shop.example>"));
        await SyncAsync();
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = false, DomainPattern = "shop.example", Category = Categories.Junk });
        var preview = await PreviewAsync(junk);
        _mailbox.FailBatchOn = "m1";

        await Assert.ThrowsAsync<HttpRequestException>(() => ApplyAsync(preview.Id, junk));
        await using (var db = _db.Create())
            Assert.Empty(await db.Classifications.ToListAsync());
        _mailbox.FailBatchOn = null;
        var outcome = await ApplyAsync(preview.Id, junk);

        Assert.Equal((2, 0), (outcome.Applied, outcome.Skipped));
    }

    [Fact]
    public async Task UndoGmailRefusesForEveryMail_StaysUndoable()
    {
        await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk });
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        await SyncAsync();
        _mailbox.FailBatchOn = "m1";
        _mailbox.BatchFailure = new Google.GoogleApiException("Gmail", "Bad Request") { HttpStatusCode = System.Net.HttpStatusCode.BadRequest };

        var refused = await UndoAsync(ActionReasons.Rule);
        _mailbox.FailBatchOn = null;
        var retried = await UndoAsync(ActionReasons.Rule);

        Assert.Equal((0, 1), (refused.Undone, refused.Skipped));
        Assert.Equal((1, 0), (retried.Undone, retried.Skipped));
    }

    [Fact]
    public async Task UndoThatFails_CanBeRetried()
    {
        await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true });
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"), "UNREAD");
        await SyncAsync();
        _mailbox.FailBatchOn = "m1";

        await Assert.ThrowsAsync<HttpRequestException>(() => UndoAsync(ActionReasons.Rule));
        _mailbox.FailBatchOn = null;
        var outcome = await UndoAsync(ActionReasons.Rule);

        Assert.Equal((1, 0), (outcome.Undone, outcome.Skipped));
        await using var db = _db.Create();
        Assert.Equal(ClassificationSource.User, (await db.Classifications.SingleAsync()).Source);
    }

    [Fact]
    public async Task AppliedPreview_DoesNotCountTowardTheHourlyCap()
    {
        _mailbox.Added("old1", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("old2", Headers("Shop <ads@shop.example>"));
        await SyncAsync();
        var junk = await AddRuleAsync(new Rule { Name = "Rác", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk });
        await ApplyAsync((await PreviewAsync(junk)).Id, junk);

        _mailbox.Added("new", Headers("Shop <ads@shop.example>"));
        await SyncAsync(RuleOptions.Default with { HourlyCap = 1 });

        await using var db = _db.Create();
        Assert.Null((await db.Accounts.SingleAsync()).RulesPausedUntilUtc);
        Assert.Equal(MessageState.Ruled, (await db.Messages.SingleAsync(m => m.GmailId == "new")).State);
    }

    private async Task SyncAsync(RuleOptions? rules = null)
    {
        await using var db = _db.Create();
        var account = await db.Accounts.SingleAsync();
        await AccountSync.RunAsync(db, account, _mailbox, new ClaudeLoginOptions(null, ClaudeLoginOptions.DefaultLabel), rules ?? RuleOptions.Default,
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

    private async Task<PreviewResult> PreviewAsync(Rule rule)
    {
        await using var db = _db.Create();
        return await RulePreview.CreateAsync(db, rule, RuleOptions.Default, Now, CancellationToken.None);
    }

    private async Task<ApplyOutcome> ApplyAsync(Guid previewId, Rule rule)
    {
        await using var db = _db.Create();
        var preview = await db.Previews.AsNoTracking().SingleAsync(p => p.Id == previewId);
        return await RulePreview.ApplyAsync(db, RulePreview.IdsOf(preview), rule, AccountId, _mailbox, RuleOptions.Default, Now, NullLogger.Instance, CancellationToken.None);
    }

    private async Task<UndoOutcome> UndoAsync(string reason)
    {
        await using var db = _db.Create();
        var entry = await db.ActionLogs.SingleAsync(l => l.Reason == reason);
        Assert.True(ActionUndo.CanUndo(entry, Now));
        return await ActionUndo.UndoAsync(db, entry, _mailbox, Now, CancellationToken.None);
    }
}
