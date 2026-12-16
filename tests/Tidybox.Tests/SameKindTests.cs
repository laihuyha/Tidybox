using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Actions;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;
using static Tidybox.Tests.TestMail;

namespace Tidybox.Tests;

public sealed class SameKindTests : IDisposable
{
    private const string AccountId = "acct-1";

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeMailbox _mailbox = new();

    public SameKindTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = AccountId, Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = _clock.Now.UtcDateTime });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private DateTime Now => _clock.Now.UtcDateTime;

    [Fact]
    public async Task Move_PutsTheOddReceiptWithItsKindDeletesTheEmptiedLabelAndUndoBringsItBack()
    {
        string[] ids = ["r1", "r2", "r3", "odd"];
        foreach (var id in ids) _mailbox.Added(id, Headers("Grab <no-reply@grab.example>", $"Your Grab E-Receipt {id.Length}"), "UNREAD");
        await SyncAsync();
        await using (var db = _db.Create())
        {
            await AiApply.BackfillAsync(db, AiOptions.Default, RuleOptions.Default, Now, CancellationToken.None);
            foreach (var id in ids) await DecideAsync(db, id, id == "odd" ? Categories.Orders : Categories.Bills);
            await AiApply.ApplyAsync(db, AccountId, _mailbox, 0.8, AiOptions.Default, RuleOptions.Default.PaymentKeywords, Now, NullLogger.Instance, CancellationToken.None);
        }
        var ordersLabel = _mailbox.UserLabel($"{Categories.Root}/{Categories.Orders}/{Categories.Other}");
        var billsLabel = _mailbox.UserLabel($"{Categories.Root}/{Categories.Bills}/{Categories.Other}");

        IReadOnlyList<SameKindMove> moves;
        await using (var db = _db.Create())
            moves = SameKind.Plan(await SameKind.FiledAsync(db, null, CancellationToken.None));
        Assert.Equal((Categories.Orders, Categories.Bills), (Assert.Single(moves).From, moves[0].To));

        await using (var db = _db.Create())
        {
            var (outcome, removed) = await SameKind.MoveAsync(db, AccountId, _mailbox, moves, Now, NullLogger.Instance, CancellationToken.None);
            Assert.Equal((1, 0), (outcome.Applied, outcome.Skipped));
            Assert.Equal([ordersLabel], removed);
            Assert.Equal([$"{Categories.Root}/{Categories.Orders}/{Categories.Other}"],
                await LabelPrune.EmptyAsync(_mailbox, delete: true, removed, CancellationToken.None));
        }
        Assert.Equal([ordersLabel], _mailbox.DeletedLabels);

        await using (var db = _db.Create())
        {
            var log = await db.ActionLogs.SingleAsync(l => l.Reason == ActionReasons.SameKind);
            var moved = _mailbox.BatchModifications[^1];
            Assert.Equal((["odd"], [billsLabel], [ordersLabel]), (moved.Ids, moved.Add, moved.Remove), TupleOfArrays);
            var undo = await ActionUndo.UndoAsync(db, log, _mailbox, Now, CancellationToken.None);
            Assert.Equal((1, 0), (undo.Undone, undo.Skipped));
        }
        var recreated = _mailbox.UserLabel($"{Categories.Root}/{Categories.Orders}/{Categories.Other}");
        Assert.NotEqual(ordersLabel, recreated);
        var undone = _mailbox.BatchModifications[^1];
        Assert.Equal((["odd"], [recreated], [billsLabel]), (undone.Ids, undone.Add, undone.Remove), TupleOfArrays);
    }

    [Fact]
    public async Task Prune_TakesOnlyEmptyHubSubLabelsDeepestFirst()
    {
        string Label(string name) => _mailbox.UserLabel(name);
        var bank = Label("Hub/Hoá đơn/Ngân hàng");
        var bankChild = Label("Hub/Hoá đơn/Ngân hàng/VCB");
        Label("Hub/Hoá đơn");
        Label("Hub/!Claude-Login");
        Label("Riêng/Khác/Cũ");
        _mailbox.Added("m", Headers("Shop <a@shop.example>"), Label("Hub/Quảng cáo/Shop"));

        Assert.Equal(["Hub/Hoá đơn/Ngân hàng/VCB", "Hub/Hoá đơn/Ngân hàng"], await LabelPrune.EmptyAsync(_mailbox, delete: false, null, CancellationToken.None));
        Assert.Empty(_mailbox.DeletedLabels);

        await LabelPrune.EmptyAsync(_mailbox, delete: true, null, CancellationToken.None);
        Assert.Equal([bankChild, bank], _mailbox.DeletedLabels);
    }

    [Fact]
    public void Split_ListsSendersInSeveralGroupsLeavingRulesAndKeptSendersOut()
    {
        Filed F(string sender, string category, ClassificationSource source = ClassificationSource.Ai) =>
            new(1, AccountId, sender, SameKind.KindOf(sender, "x"), category, source);
        List<Filed> filed =
        [
            F("news@a.vn", Categories.Newsletters), F("news@a.vn", Categories.Newsletters), F("news@a.vn", Categories.Promotions),
            F("bank@b.vn", Categories.Bills), F("bank@b.vn", Categories.Security, ClassificationSource.Rule),
            F("grab@c.vn", Categories.Bills), F("grab@c.vn", Categories.Promotions),
        ];

        var split = SameKind.Split(filed, new HashSet<string> { "grab@c.vn" });

        var sender = Assert.Single(split);
        Assert.Equal(("news@a.vn", 3, 3), (sender.Sender, sender.Total, sender.ByAi));
        Assert.Equal(new[] { (Categories.Newsletters, 2), (Categories.Promotions, 1) }, sender.Groups);
    }

    private static async Task DecideAsync(TidyboxDb db, string gmailId, string category)
    {
        var job = await db.AiJobs.Join(db.Messages.Where(m => m.GmailId == gmailId), j => j.MessageId, m => m.Id, (j, _) => j).SingleAsync();
        (job.State, job.Category, job.Confidence, job.Action) = (AiJobState.Ready, category, 0.9, "none");
        await db.SaveChangesAsync();
    }

    private async Task SyncAsync()
    {
        await using var db = _db.Create();
        var account = await db.Accounts.SingleAsync();
        await AccountSync.RunAsync(db, account, _mailbox, new ClaudeLoginOptions(null, ClaudeLoginOptions.DefaultLabel), RuleOptions.Default,
            false, _clock, NullLogger.Instance, CancellationToken.None);
    }
}
