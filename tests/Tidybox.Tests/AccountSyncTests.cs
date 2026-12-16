using System.Net;
using System.Text.Json;
using Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

using static Tidybox.Tests.TestMail;

namespace Tidybox.Tests;

public sealed class AccountSyncTests : IDisposable
{
    private const string Domain = "mail.example";
    private const string AccountId = "acct-1";
    private static readonly DateTime ConnectedAt = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeMailbox _mailbox = new();

    public AccountSyncTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = AccountId, Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = ConnectedAt });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Round_ReportsWhatChanged()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.Added("m2", ClaudeLoginMessage(dmarc: "pass"));

        var summary = await RunAsync(null);

        Assert.Equal(new SyncSummary(2, 2, 0, 0), summary);
    }

    [Fact]
    public async Task Round_NeverLogsSubjectSenderOrLabelNames()
    {
        _mailbox.Added("m1", Headers("Secret Sender <owner@secret-bank.example>", "SecretSubject statement", dmarcPassFor: "secret-bank.example"));
        _mailbox.Added("m2", Headers("other@secret-shop.example", "SecretSubject order"));
        var log = new ListLogger();

        await using (var db = _db.Create())
        {
            var account = await db.Accounts.SingleAsync(a => a.Id == AccountId);
            await AccountSync.RunAsync(db, account, new LoggingMailbox(_mailbox, AccountId, log), new ClaudeLoginOptions(Domain, ClaudeLoginOptions.DefaultLabel),
                RuleOptions.Default, recheckLabel: true, _clock, log, CancellationToken.None);
        }

        Assert.NotEmpty(log.Entries);
        var text = log.AllText();
        Assert.DoesNotContain("Secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ClaudeLoginOptions.DefaultLabel, text);
    }

    [Fact]
    public async Task GenuineLoginMail_GetsLabelImmediately()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));

        await RunAsync(Domain);

        Assert.Equal([("m1", FakeMailbox.LabelId, (string?)null)], _mailbox.Modifications);
        var account = await LoadAccountAsync();
        Assert.Equal(150UL, account.HistoryId);
        Assert.Equal(_clock.Now.UtcDateTime, account.LastSyncAtUtc);
        await using var db = _db.Create();
        var log = Assert.Single(await db.ActionLogs.ToListAsync());
        Assert.Equal("claude-login-verified", log.Reason);
        Assert.Contains("m1", log.GmailIdsJson);
        Assert.Equal(FakeMailbox.LabelId, (await db.GmailLabels.SingleAsync()).GmailLabelId);
    }

    [Fact]
    public async Task SpoofedMailCarryingFilterLabel_LosesIt()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "fail"), FakeMailbox.LabelId);

        await RunAsync(Domain);

        Assert.Equal([("m1", (string?)null, FakeMailbox.LabelId)], _mailbox.Modifications);
        await using var db = _db.Create();
        Assert.Equal("claude-login-unverified", (await db.ActionLogs.SingleAsync()).Reason);
    }

    [Fact]
    public async Task SpoofedMailWithoutLabel_IsLeftAlone()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "fail"));

        await RunAsync(Domain);

        Assert.Empty(_mailbox.Modifications);
        Assert.Equal(150UL, (await LoadAccountAsync()).HistoryId);
    }

    [Fact]
    public async Task OtherMail_IsLeftAlone()
    {
        _mailbox.Added("m1", [new("Subject", "Hello"), new("From", "a@b.example")]);

        await RunAsync(Domain);

        Assert.Empty(_mailbox.Modifications);
        Assert.Equal(150UL, (await LoadAccountAsync()).HistoryId);
    }

    [Fact]
    public async Task FailureMidBatch_DoesNotAdvanceHistory()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.Added("m2", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.FailOnMessage = "m2";

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));

        var account = await LoadAccountAsync();
        Assert.Equal(100UL, account.HistoryId);
        Assert.Null(account.LastSyncAtUtc);
    }

    [Fact]
    public async Task ExpiredHistory_RecordsGapAndRestartsFromNow()
    {
        _mailbox.HistoryExpired = true;

        await RunAsync(Domain);

        var account = await LoadAccountAsync();
        Assert.Equal(ConnectedAt, account.GapFromUtc);
        Assert.Equal(_clock.Now.UtcDateTime, account.GapToUtc);
        Assert.Equal(FakeMailbox.CurrentHistoryId, account.HistoryId);
        Assert.Empty(_mailbox.Modifications);
    }

    [Fact]
    public async Task RuleOff_StillCreatesLabelAndStoresMailButChangesNothing()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));

        await RunAsync(claudeLoginDomain: null);

        Assert.Equal(1, _mailbox.EnsureLabelCalls);
        Assert.Empty(_mailbox.Modifications);
        Assert.Equal("m1", (await SingleMessageAsync()).GmailId);
        Assert.Equal(150UL, (await LoadAccountAsync()).HistoryId);
    }

    [Fact]
    public async Task NewMail_IsStoredWithItsHeaders()
    {
        _mailbox.Added("m1",
        [
            new("From", "Shop <Orders@Shop.Example>"),
            new("Subject", "Đơn hàng của bạn"),
            new("List-Id", "News <news.shop.example>"),
            new("List-Unsubscribe", "<mailto:unsubscribe@shop.example>"),
        ], "UNREAD");

        await RunAsync(Domain);

        var message = await SingleMessageAsync();
        Assert.Equal(("orders@shop.example", "shop.example"), (message.FromAddress, message.FromDomain));
        Assert.Equal("Đơn hàng của bạn", message.Subject);
        Assert.Equal("News <news.shop.example>", message.ListId);
        Assert.True(message.HasUnsubscribe);
        Assert.Equal("t-m1", message.ThreadId);
        Assert.Equal(FakeMailbox.ReceivedAt, message.InternalDateUtc);
        Assert.Equal(["INBOX", "UNREAD"], JsonSerializer.Deserialize<string[]>(message.LabelIdsJson)!);
        Assert.True(message.IsInbound);
        Assert.False(message.IsDeleted);
        Assert.Equal(MessageState.NoMatch, message.State);
    }

    [Fact]
    public async Task UnparsableFrom_StillStoresTheAddressInsideBrackets()
    {
        _mailbox.Added("m1", [new("From", "=?UTF-8?B?Q8O0bmcgdHk=?=, Ltd <billing@corp.example>")]);

        await RunAsync(Domain);

        Assert.Equal("corp.example", (await SingleMessageAsync()).FromDomain);
    }

    [Fact]
    public async Task SentMail_IsStoredAsOutboundAndNotChecked()
    {
        _mailbox.Sent("s1", ClaudeLoginMessage(dmarc: "fail"), FakeMailbox.LabelId);

        await RunAsync(Domain);

        Assert.False((await SingleMessageAsync()).IsInbound);
        Assert.Empty(_mailbox.Modifications);
    }

    [Fact]
    public async Task Drafts_AreNeitherFetchedNorStored()
    {
        _mailbox.Draft("d1");

        await RunAsync(Domain);

        Assert.Equal(0, _mailbox.MetadataCalls);
        await using var db = _db.Create();
        Assert.Empty(await db.Messages.ToListAsync());
    }

    [Fact]
    public async Task ClaudeLoginMail_GetsItsLabelButNoRule()
    {
        await AddRuleAsync(new Rule { Name = "Claude", Enabled = true, SubjectContains = "secure link", Category = Categories.Junk });
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));

        await RunAsync(Domain);

        Assert.Equal(MessageState.NoMatch, (await SingleMessageAsync()).State);
        Assert.Equal([("m1", FakeMailbox.LabelId, (string?)null)], _mailbox.Modifications);
        Assert.Empty(_mailbox.BatchModifications);
    }

    [Fact]
    public async Task MailSeenAgain_IsFetchedAndStoredOnce()
    {
        _mailbox.Added("m1", [new("Subject", "Hello")]);

        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Equal(1, _mailbox.MetadataCalls);
        await SingleMessageAsync();
    }

    [Fact]
    public async Task MailDeletedInGmail_IsFlaggedDeleted()
    {
        _mailbox.Added("m1", [new("Subject", "Hello")]);
        await RunAsync(Domain);

        _mailbox.Deleted("m1");
        await RunAsync(Domain);

        Assert.True((await SingleMessageAsync()).IsDeleted);
    }

    [Fact]
    public async Task LabelChangesInGmail_UpdateStoredLabels()
    {
        _mailbox.Added("m1", [new("Subject", "Hello")], "UNREAD");
        await RunAsync(Domain);

        _mailbox.LabelsChanged("m1", added: ["Label_9"], removed: ["UNREAD", "INBOX"]);
        await RunAsync(Domain);

        Assert.Equal(["Label_9"], JsonSerializer.Deserialize<string[]>((await SingleMessageAsync()).LabelIdsJson)!);
    }

    [Fact]
    public async Task FailedLabelChange_LeavesMailForTheNextRound()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.FailModifyOn = "m1";
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));

        _mailbox.FailModifyOn = null;
        await RunAsync(Domain);

        Assert.Equal([("m1", FakeMailbox.LabelId, (string?)null)], _mailbox.Modifications);
        Assert.Equal("m1", (await SingleMessageAsync()).GmailId);
    }

    [Fact]
    public async Task LabelChangeGmailRejectsForOneMessage_StillStoresIt()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.FailModifyOn = "m1";
        _mailbox.ModifyFailure = new GoogleApiException("Gmail", "Bad Request") { HttpStatusCode = HttpStatusCode.BadRequest };

        await RunAsync(Domain);

        Assert.Equal("m1", (await SingleMessageAsync()).GmailId);
        await using var db = _db.Create();
        Assert.Empty(await db.ActionLogs.ToListAsync());
    }

    [Fact]
    public async Task MailFetchedBeforeAFailure_IsKeptForTheNextRound()
    {
        _mailbox.Added("m1", [new("Subject", "Hello")]);
        _mailbox.Added("m2", [new("Subject", "Hello")]);
        _mailbox.FailOnMessage = "m2";
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));

        _mailbox.FailOnMessage = null;
        await RunAsync(Domain);

        Assert.Equal(3, _mailbox.MetadataCalls);
        await using var db = _db.Create();
        Assert.Equal(2, await db.Messages.CountAsync());
    }

    [Fact]
    public async Task BulkLabelChangeOnManyOldMessages_DoesNotBreakTheRound()
    {
        for (var i = 0; i < 40_000; i++)
            _mailbox.LabelsChanged($"old{i}", added: [], removed: ["UNREAD"]);

        await RunAsync(Domain);

        Assert.Equal(150UL, (await LoadAccountAsync()).HistoryId);
    }

    [Fact]
    public async Task QuietMailbox_DoesNotRecheckKnownLabel()
    {
        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Equal(1, _mailbox.EnsureLabelCalls);
    }

    [Fact]
    public async Task PermanentErrorOnOneMessage_IsSkipped()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.Added("m2", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.FailOnMessage = "m1";
        _mailbox.Failure = new GoogleApiException("Gmail", "Bad Request") { HttpStatusCode = HttpStatusCode.BadRequest };

        await RunAsync(Domain);

        Assert.Equal([("m2", FakeMailbox.LabelId, (string?)null)], _mailbox.Modifications);
        Assert.Equal(150UL, (await LoadAccountAsync()).HistoryId);
    }

    [Fact]
    public async Task RejectedLabelChange_LeavesNoActionLog()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.FailModifyOn = "m1";
        _mailbox.ModifyFailure = new GoogleApiException("Gmail", "Too Many Requests") { HttpStatusCode = HttpStatusCode.TooManyRequests };

        await Assert.ThrowsAsync<GoogleApiException>(() => RunAsync(Domain));

        await using var db = _db.Create();
        Assert.Empty(await db.ActionLogs.ToListAsync());
    }

    [Fact]
    public async Task LabelChangeWithUnknownOutcome_KeepsActionLog()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.FailModifyOn = "m1";

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));

        await using var db = _db.Create();
        Assert.Single(await db.ActionLogs.ToListAsync());
    }

    [Fact]
    public async Task SameMessageSeenAgain_IsChangedOnce()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));

        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Single(_mailbox.Modifications);
        await using var db = _db.Create();
        Assert.Single(await db.ActionLogs.ToListAsync());
    }

    [Fact]
    public async Task RecheckLabel_EnsuresLabelEvenOnQuietMailbox()
    {
        await RunAsync(Domain);
        await RunAsync(Domain, recheckLabel: true);

        Assert.Equal(2, _mailbox.EnsureLabelCalls);
    }

    [Fact]
    public async Task RecheckLabel_LabelsVerifiedMailStoredWhileTheRuleWasOff_Once()
    {
        _mailbox.Added("m1", ClaudeLoginMessage(dmarc: "pass"));
        _mailbox.Added("m2", ClaudeLoginMessage(dmarc: "fail"));
        await RunAsync(null);

        await RunAsync(Domain, recheckLabel: true);
        await RunAsync(Domain, recheckLabel: true);

        var change = Assert.Single(_mailbox.BatchModifications);
        Assert.Equal((["m1"], [FakeMailbox.LabelId], []), (change.Ids, change.Add, change.Remove), TupleOfArrays);
        await using var db = _db.Create();
        Assert.Contains(FakeMailbox.LabelId, JsonSerializer.Deserialize<string[]>((await db.Messages.SingleAsync(m => m.GmailId == "m1")).LabelIdsJson)!);
        Assert.Equal("claude-login-verified", (await db.ActionLogs.SingleAsync()).Reason);
    }

    [Fact]
    public async Task SecondExpiredHistory_KeepsStartOfFirstGap()
    {
        _mailbox.HistoryExpired = true;
        await RunAsync(Domain);
        _clock.Now += TimeSpan.FromDays(9);

        await RunAsync(Domain);

        var account = await LoadAccountAsync();
        Assert.Equal(ConnectedAt, account.GapFromUtc);
        Assert.Equal(_clock.Now.UtcDateTime, account.GapToUtc);
    }

    [Fact]
    public async Task EveryRound_StoresInboxUnread()
    {
        _mailbox.InboxUnread = 7;

        await RunAsync(claudeLoginDomain: null);

        Assert.Equal(7, (await LoadAccountAsync()).InboxUnread);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task InboxUnreadFailing_KeepsTheOldCountAndTheRoundGoesOn(HttpStatusCode status)
    {
        _mailbox.InboxUnread = 7;
        await RunAsync(Domain);
        _mailbox.InboxUnreadFailure = new GoogleApiException("Gmail", "Precondition check failed.") { HttpStatusCode = status };
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));

        await RunAsync(Domain);

        Assert.Equal(7, (await LoadAccountAsync()).InboxUnread);
        await using var db = _db.Create();
        Assert.Equal("m1", (await db.Messages.SingleAsync()).GmailId);
    }

    [Fact]
    public async Task InboxUnreadUnauthorized_StillFailsTheRound()
    {
        _mailbox.InboxUnreadFailure = new GoogleApiException("Gmail", "Unauthorized") { HttpStatusCode = HttpStatusCode.Unauthorized };

        await Assert.ThrowsAsync<GoogleApiException>(() => RunAsync(Domain));
    }

    [Fact]
    public async Task ConfiguredLabelName_IsTheOneCreatedAndStored()
    {
        await RunAsync(Domain, labelName: "Priority/Claude");

        Assert.Equal("Priority/Claude", _mailbox.LastEnsuredName);
        await using var db = _db.Create();
        Assert.Equal("Priority/Claude", (await db.GmailLabels.SingleAsync()).Name);
    }

    [Fact]
    public async Task MailAResortStoredDuringTheRound_DoesNotFailTheRound()
    {
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("m2", Headers("News <news@news.example>"));
        _mailbox.BeforeMetadata = id =>
        {
            if (id != "m1") return;
            using var db = _db.Create();
            db.Messages.Add(new Message { AccountId = AccountId, GmailId = "m1", LabelIdsJson = "[\"INBOX\"]", IsInbound = true });
            db.SaveChanges();
        };

        await RunAsync(Domain);

        await using var check = _db.Create();
        Assert.Equal(["m1", "m2"], await check.Messages.OrderBy(m => m.GmailId).Select(m => m.GmailId).ToListAsync());
        Assert.Equal(150UL, (await check.Accounts.SingleAsync()).HistoryId);
    }

    [Fact]
    public async Task MatchingMail_WithoutDmarc_GetsTheLabelButIsNotMarkedReadOrImportant()
    {
        var rule = JunkFromShop();
        rule.MarkImportant = true;
        await AddRuleAsync(rule);
        _mailbox.Added("m1", Headers("Shop <ads@mail.shop.example>"), "UNREAD");

        await RunAsync(Domain);

        var change = Assert.Single(_mailbox.BatchModifications);
        Assert.Equal((["m1"], [_mailbox.UserLabel("Hub/Rác/Khác")], []), (change.Ids, change.Add, change.Remove), TupleOfArrays);
    }

    [Fact]
    public async Task MatchingMail_GetsCategoryLabelAndIsMarkedRead()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@mail.shop.example>", dmarcPassFor: "mail.shop.example"), "UNREAD");

        await RunAsync(Domain);

        var change = Assert.Single(_mailbox.BatchModifications);
        Assert.Equal((["m1"], [_mailbox.UserLabel("Hub/Rác/Khác")], ["UNREAD"]), (change.Ids, change.Add, change.Remove), TupleOfArrays);
        await using var db = _db.Create();
        Assert.Equal(MessageState.Ruled, (await db.Messages.SingleAsync()).State);
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal((Categories.Junk, "Hub/Rác/Khác", ClassificationSource.Rule), (classification.Category, classification.LabelPath, classification.Source));
        var log = await db.ActionLogs.SingleAsync();
        Assert.Equal(("rule", classification.RuleId), (log.Reason, log.RuleId));
    }

    [Fact]
    public async Task KnownServicePassingDmarc_GetsItsOwnSubLabel()
    {
        await AddServiceAsync("facebookmail.com", "Facebook");
        await AddRuleAsync(new Rule { Name = "Bảo mật", Enabled = true, SubjectContains = "đăng nhập", Category = Categories.Security });
        _mailbox.Added("m1", Headers("Facebook <security@facebookmail.com>", "Đăng nhập mới", dmarcPassFor: "facebookmail.com"));

        await RunAsync(Domain);

        Assert.Equal("Hub/Bảo mật/Facebook", _mailbox.LastEnsuredName);
    }

    [Fact]
    public async Task KnownServiceWithoutDmarc_GoesToOther()
    {
        await AddServiceAsync("facebookmail.com", "Facebook");
        await AddRuleAsync(new Rule { Name = "Bảo mật", Enabled = true, SubjectContains = "đăng nhập", Category = Categories.Security });
        _mailbox.Added("m1", Headers("Facebook <security@facebookmail.com>", "Đăng nhập mới"));

        await RunAsync(Domain);

        Assert.Equal("Hub/Bảo mật/Khác", _mailbox.LastEnsuredName);
    }

    [Fact]
    public async Task PaymentMail_IsNeverJunkAndFallsToTheNextRule()
    {
        await AddRuleAsync(JunkFromShop());
        await AddRuleAsync(new Rule { Name = "Đơn hàng", Priority = 1, Enabled = true, DomainPattern = "shop.example", Category = Categories.Orders });
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>", "Xac nhan thanh toan"));

        await RunAsync(Domain);

        await using var db = _db.Create();
        Assert.Equal(Categories.Orders, (await db.Classifications.SingleAsync()).Category);
    }

    [Fact]
    public async Task RuledMail_KeepsItsRuleClassificationAcrossRounds()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));

        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Single(_mailbox.BatchModifications);
        await using var db = _db.Create();
        Assert.Equal(ClassificationSource.Rule, (await db.Classifications.SingleAsync()).Source);
    }

    [Fact]
    public async Task MailMovedByHandToAnotherCategory_IsKeptAndLosesTheOldLabel()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        await RunAsync(Domain);
        var junk = _mailbox.UserLabel("Hub/Rác/Khác");
        var work = _mailbox.UserLabel("Hub/Công việc");

        _mailbox.LabelsChanged("m1", added: [work], removed: []);
        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Equal(2, _mailbox.BatchModifications.Count);
        var drop = _mailbox.BatchModifications[1];
        Assert.Equal((["m1"], [], [junk]), (drop.Ids, drop.Add, drop.Remove), TupleOfArrays);
        await using var db = _db.Create();
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal((Categories.Work, "Hub/Công việc", ClassificationSource.User), (classification.Category, classification.LabelPath, classification.Source));
        Assert.Equal("user-moved", (await db.ActionLogs.OrderBy(l => l.Id).LastAsync()).Reason);
    }

    [Fact]
    public async Task HubLabelRemovedByHand_ClearsTheCategoryAndIsNotPutBack()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        await RunAsync(Domain);

        _mailbox.LabelsChanged("m1", added: [], removed: [_mailbox.UserLabel("Hub/Rác/Khác")]);
        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Single(_mailbox.BatchModifications);
        await using var db = _db.Create();
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal(((string?)null, ClassificationSource.User), (classification.Category, classification.Source));
    }

    [Fact]
    public async Task MailMovedToAnotherServiceInTheSameCategory_TakesThatLabelPath()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        await RunAsync(Domain);
        var other = _mailbox.UserLabel("Hub/Rác/Khác");

        _mailbox.LabelsChanged("m1", added: [_mailbox.UserLabel("Hub/Rác/Shop")], removed: []);
        await RunAsync(Domain);

        var drop = _mailbox.BatchModifications[^1];
        Assert.Equal((["m1"], [], [other]), (drop.Ids, drop.Add, drop.Remove), TupleOfArrays);
        await using var db = _db.Create();
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal(("Hub/Rác/Shop", ClassificationSource.User), (classification.LabelPath, classification.Source));
    }

    [Fact]
    public async Task OldLabelRemovalThatTimesOut_IsRetriedNextRound()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        await RunAsync(Domain);
        var junk = _mailbox.UserLabel("Hub/Rác/Khác");
        _mailbox.LabelsChanged("m1", added: [_mailbox.UserLabel("Hub/Công việc")], removed: []);
        _mailbox.FailBatchOn = "m1";

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));
        _mailbox.FailBatchOn = null;
        await RunAsync(Domain);

        var drop = _mailbox.BatchModifications[^1];
        Assert.Equal((["m1"], [], [junk]), (drop.Ids, drop.Add, drop.Remove), TupleOfArrays);
        await using var db = _db.Create();
        Assert.False((await db.Classifications.SingleAsync()).CleanupPending);
    }

    [Fact]
    public async Task HourlyCap_MailRetriedAfterAGmailTimeout_DoesNotCountAgainstItself()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("m2", Headers("Shop <ads@shop.example>"));
        var capOfTwo = RuleOptions.Default with { HourlyCap = 2 };
        _mailbox.FailBatchOn = "m1";

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain, rules: capOfTwo));
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain, rules: capOfTwo));
        _mailbox.FailBatchOn = null;
        await RunAsync(Domain, rules: capOfTwo);

        Assert.Null((await LoadAccountAsync()).RulesPausedUntilUtc);
        await using var db = _db.Create();
        Assert.All(await db.Messages.ToListAsync(), m => Assert.Equal(MessageState.Ruled, m.State));
    }

    [Fact]
    public async Task HourlyCap_PausesRulesAndLeavesTheRestNew()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("m2", Headers("Shop <ads@shop.example>"));
        var capOfOne = RuleOptions.Default with { HourlyCap = 1 };

        await RunAsync(Domain, rules: capOfOne);
        await RunAsync(Domain, rules: capOfOne);

        Assert.Single(Assert.Single(_mailbox.BatchModifications).Ids);
        Assert.Equal(DateTime.MaxValue, (await LoadAccountAsync()).RulesPausedUntilUtc);
        await using var db = _db.Create();
        Assert.Equal([MessageState.New, MessageState.Ruled], (await db.Messages.Select(m => m.State).ToListAsync()).Order());
    }

    [Fact]
    public async Task SentAndSpamMail_AreLeftToTheUser()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Sent("s1", Headers("Me <me@shop.example>"));
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"), "SPAM");

        await RunAsync(Domain);

        Assert.Empty(_mailbox.BatchModifications);
        await using var db = _db.Create();
        Assert.All(await db.Messages.ToListAsync(), m => Assert.Equal(MessageState.Skipped, m.State));
    }

    [Fact]
    public async Task GmailRefusingOneMessage_SkipsOnlyThatMessageAndHistoryMovesOn()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.Added("m2", Headers("Shop <ads@shop.example>"));
        _mailbox.FailBatchOn = "m1";
        _mailbox.BatchFailure = new GoogleApiException("Gmail", "Not Found") { HttpStatusCode = HttpStatusCode.NotFound };

        await RunAsync(Domain);

        Assert.Equal((ulong?)150, (await LoadAccountAsync()).HistoryId);
        await using var db = _db.Create();
        var messages = await db.Messages.ToDictionaryAsync(m => m.GmailId);
        Assert.Equal((MessageState.Skipped, MessageState.Ruled), (messages["m1"].State, messages["m2"].State));
        Assert.Equal(messages["m2"].Id, (await db.Classifications.SingleAsync()).MessageId);
        Assert.Equal("[\"m2\"]", (await db.ActionLogs.SingleAsync()).GmailIdsJson);
    }

    [Fact]
    public async Task TimeoutAfterGmailApplied_KeepsTheRuleClassificationWhenTheLabelComesBack()
    {
        var rule = JunkFromShop();
        rule.NoAi = true;
        await AddRuleAsync(rule);
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.FailBatchOn = "m1";
        _mailbox.BatchFailsAfterLanding = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));
        _mailbox.FailBatchOn = null;
        await RunAsync(Domain);
        await RunAsync(Domain);

        Assert.Single(_mailbox.BatchModifications);
        await using var db = _db.Create();
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal((ClassificationSource.Rule, true), (classification.Source, classification.NoAi));
        Assert.Equal(MessageState.Ruled, (await db.Messages.SingleAsync()).State);
        Assert.False((await db.ActionLogs.SingleAsync()).Unconfirmed);
    }

    [Fact]
    public async Task TimeoutBeforeGmailApplied_LeavesOneConfirmedLogRowAfterTheRetry()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        _mailbox.FailBatchOn = "m1";

        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain));
        await using (var during = _db.Create())
            Assert.True((await during.ActionLogs.SingleAsync()).Unconfirmed);
        _mailbox.FailBatchOn = null;
        await RunAsync(Domain);

        await using var db = _db.Create();
        Assert.False((await db.ActionLogs.SingleAsync()).Unconfirmed);
    }

    [Fact]
    public async Task HourlyCap_IgnoresAChangeThatNeverLanded()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"));
        var capOfOne = RuleOptions.Default with { HourlyCap = 1 };
        _mailbox.FailBatchOn = "m1";
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Domain, rules: capOfOne));
        _mailbox.FailBatchOn = null;
        _mailbox.LabelsChanged("m1", added: [_mailbox.UserLabel("Hub/Công việc")], removed: []);
        _mailbox.Added("m2", Headers("Shop <ads@shop.example>"));

        await RunAsync(Domain, rules: capOfOne);

        Assert.Null((await LoadAccountAsync()).RulesPausedUntilUtc);
        await using var db = _db.Create();
        Assert.Equal(MessageState.Ruled, (await db.Messages.SingleAsync(m => m.GmailId == "m2")).State);
    }

    [Fact]
    public async Task NewMailAlreadyUnderHub_KeepsThatCategory()
    {
        await AddRuleAsync(JunkFromShop());
        _mailbox.Added("m1", Headers("Shop <ads@shop.example>"), _mailbox.UserLabel("Hub/Công việc"));

        await RunAsync(Domain);

        Assert.Empty(_mailbox.BatchModifications);
        await using var db = _db.Create();
        var classification = await db.Classifications.SingleAsync();
        Assert.Equal((Categories.Work, ClassificationSource.User), (classification.Category, classification.Source));
        Assert.Equal(MessageState.Skipped, (await db.Messages.SingleAsync()).State);
    }

    private static Rule JunkFromShop() =>
        new() { Name = "Rác shop", Enabled = true, DomainPattern = "shop.example", Category = Categories.Junk, MarkRead = true };

    private async Task AddRuleAsync(Rule rule)
    {
        await using var db = _db.Create();
        db.Rules.Add(rule);
        await db.SaveChangesAsync();
    }

    private async Task AddServiceAsync(string domain, string name)
    {
        await using var db = _db.Create();
        db.ServiceDomains.Add(new ServiceDomain { Domain = domain, Name = name, Source = ServiceSource.User });
        await db.SaveChangesAsync();
    }

    private static MessageHeader[] ClaudeLoginMessage(string dmarc) =>
    [
        new("Subject", ClaudeLoginRule.Subject),
        new("From", "Claude <no-reply@mail.example>"),
        new("Authentication-Results", $"mx.google.com; dmarc={dmarc} (p=REJECT) header.from=mail.example"),
    ];

    private async Task<SyncSummary> RunAsync(
        string? claudeLoginDomain, string labelName = ClaudeLoginOptions.DefaultLabel, bool recheckLabel = false, RuleOptions? rules = null)
    {
        await using var db = _db.Create();
        var account = await db.Accounts.SingleAsync(a => a.Id == AccountId);
        var options = new ClaudeLoginOptions(claudeLoginDomain, labelName);
        return await AccountSync.RunAsync(db, account, _mailbox, options, rules ?? RuleOptions.Default, recheckLabel, _clock, NullLogger.Instance, CancellationToken.None);
    }

    private async Task<Account> LoadAccountAsync()
    {
        await using var db = _db.Create();
        return await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == AccountId);
    }

    private async Task<Message> SingleMessageAsync()
    {
        await using var db = _db.Create();
        return await db.Messages.AsNoTracking().SingleAsync();
    }
}
