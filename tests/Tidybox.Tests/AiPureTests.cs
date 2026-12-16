using Tidybox.Accounts;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class AiPureTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc);
    private static readonly AiOptions Options = AiOptions.Default with { BatchSize = 4 };

    private static AiCandidate Job(long id, int minutesAgo, AiPriority priority = AiPriority.New, int attempts = 0, DateTime? next = null) =>
        new(id, priority, Now.AddMinutes(-minutesAgo), attempts, next);

    [Fact]
    public void Picker_WaitsForCompanyUntilTheOldestNewMailHasWaitedLongEnough()
    {
        Assert.Empty(AiBatchPicker.Pick([Job(1, 4), Job(2, 1)], 0, Options, Now));
        Assert.Equal([1L, 2L], AiBatchPicker.Pick([Job(2, 1), Job(1, 5)], 0, Options, Now));
    }

    [Fact]
    public void Picker_SendsAFullBatchAtOnceAndKeepsTheRestForLater()
    {
        Assert.Equal([1L, 2L, 3L, 4L], AiBatchPicker.Pick([Job(1, 1), Job(2, 1), Job(3, 1), Job(4, 1), Job(5, 0)], 0, Options, Now));
    }

    [Fact]
    public void Picker_HalvesABatchThatFailedAndHonoursItsRetryTime()
    {
        Assert.Empty(AiBatchPicker.Pick([Job(1, 9, attempts: 1, next: Now.AddMinutes(1)), Job(2, 9, attempts: 1, next: Now.AddMinutes(1))], 0, Options, Now));
        var jobs = Enumerable.Range(1, 4).Select(i => Job(i, 9, attempts: 1, next: Now)).ToList();
        Assert.Equal([1L, 2L], AiBatchPicker.Pick(jobs, 0, Options, Now));
    }

    [Fact]
    public void Picker_RunsResortMailWhileNewMailGathersAndLeavesRoomForNewMail()
    {
        var backfill = Job(9, 60, AiPriority.Backfill);
        Assert.Equal([9L], AiBatchPicker.Pick([backfill], 0, Options, Now));
        Assert.Equal([9L], AiBatchPicker.Pick([backfill, Job(1, 1)], 0, Options, Now));
        Assert.Equal([1L], AiBatchPicker.Pick([backfill, Job(1, 5)], 0, Options, Now));
        Assert.Empty(AiBatchPicker.Pick([backfill], 120, Options, Now));
    }

    [Fact]
    public void Picker_TakesNothingOnceTheDailyCapIsReached()
    {
        Assert.Empty(AiBatchPicker.Pick([Job(1, 30)], Options.DailyCalls, Options, Now));
    }

    [Fact]
    public void Classifier_ReadsAnAnswerThatCoversEveryEmailOnce()
    {
        var result = Classifier.Read(FakeClaude.Ok(FakeClaude.Items(("bills", 0.9), ("junk", 0.4))), 2);

        Assert.Equal(AiRunOutcome.Ok, result.Outcome);
        Assert.Equal([Categories.Bills, Categories.Junk], result.Items.Select(i => i.Category));
    }

    [Theory]
    [InlineData("""{"type":"result","is_error":false,"structured_output":{"items":[{"id":"m1","category":"bills","action":"none","confidence":0.9,"reason":"x"}]}}""")]
    [InlineData("""{"type":"result","is_error":false,"structured_output":{"items":[{"id":"m1","category":"bills","action":"none","confidence":0.9,"reason":"x"},{"id":"m1","category":"bills","action":"none","confidence":0.9,"reason":"x"}]}}""")]
    [InlineData("""{"type":"result","is_error":false,"structured_output":{"items":[{"id":"m1","category":"bills","action":"none","confidence":0.9,"reason":"x"},{"id":"m9","category":"bills","action":"none","confidence":0.9,"reason":"x"}]}}""")]
    [InlineData("""{"type":"result","is_error":false,"structured_output":{"items":[{"id":"m1","category":"spam","action":"none","confidence":0.9,"reason":"x"},{"id":"m2","category":"bills","action":"none","confidence":0.9,"reason":"x"}]}}""")]
    [InlineData("not json")]
    [InlineData("""{"type":"result","is_error":true,"result":"Something else broke"}""")]
    public void Classifier_TreatsAWrongAnswerAsABatchError(string stdout)
    {
        Assert.Equal(AiRunOutcome.BatchError, Classifier.Read(FakeClaude.Ok(stdout), 2).Outcome);
    }

    [Theory]
    [InlineData("Not logged in · Please run /login", AiRunOutcome.NotLoggedIn)]
    [InlineData("Claude AI usage limit reached|1765000000", AiRunOutcome.LimitHit)]
    [InlineData("You've hit your weekly limit", AiRunOutcome.LimitHit)]
    public void Classifier_TellsTheLoginAndThePlanLimitApartFromBadMail(string text, AiRunOutcome expected)
    {
        Assert.Equal(expected, Classifier.ErrorOf(text).Outcome);
        Assert.Equal(AiRunOutcome.Timeout, Classifier.Read(new ClaudeRunResult(-1, "", "", 120_000, true), 1).Outcome);
    }

    [Fact]
    public void Login_ReadsOnlyWhoIsSignedInFromAuthStatus()
    {
        var signedIn = ClaudeCli.ParseLogin("""
            {"loggedIn":true,"authMethod":"claude.ai","configDirectory":"C:/x","email":"me@example.com","orgId":"o-1",
             "orgName":"Me","subscriptionType":"pro","loginExpiresAt":"2027-01-04T12:59:52.360Z"}
            """);

        Assert.Equal(new ClaudeLogin(true, "me@example.com", "Me", "pro", "claude.ai", new DateTime(2027, 1, 4, 12, 59, 52, 360, DateTimeKind.Utc)), signedIn);
        Assert.Equal(DateTimeKind.Utc, signedIn!.ExpiresUtc!.Value.Kind);
        Assert.Equal(new ClaudeLogin(false, null, null, null, null, null), ClaudeCli.ParseLogin("""{"loggedIn":false}"""));
        Assert.Null(ClaudeCli.ParseLogin("Not logged in"));
        Assert.Null(ClaudeCli.ParseLogin("[]"));
    }

    [Fact]
    public void Classifier_SendsShortIdsAndNoGmailId()
    {
        var input = Classifier.Input([new Message { AccountId = "a", GmailId = "18c0ffee", LabelIdsJson = "[]", FromAddress = "x@y.vn", Subject = "Hi", Snippet = "s" }]);

        Assert.Contains("\"id\":\"m1\"", input);
        Assert.DoesNotContain("18c0ffee", input);
    }

    [Fact]
    public void Classifier_SendsHowTheSenderIsFiledByKeyAndLeavesItOutWhenUnknown()
    {
        Message Mail(string from) => new() { AccountId = "a", GmailId = "g", LabelIdsJson = "[]", FromAddress = from, Subject = "Hi" };
        var input = Classifier.Input([Mail("shop@x.vn"), Mail("new@y.vn")],
            m => m.FromAddress == "shop@x.vn" ? new Dictionary<string, int> { [Categories.Bills] = 64, [Categories.Promotions] = 20 } : []);

        Assert.Contains("\"filedBefore\":{\"bills\":64,\"promotions\":20}", input);
        Assert.Equal(1, input.Split("filedBefore").Length - 1);
    }

    [Fact]
    public void Coverage_NamesOneCausePerUnlabelledMail()
    {
        Message Mail(MessageState state = MessageState.NoMatch, string subject = "Hi") =>
            new() { AccountId = "a", GmailId = "g", LabelIdsJson = "[]", IsInbound = true, State = state, Subject = subject };

        Assert.Equal("f:filed-in-db-not-in-gmail", Coverage.CauseOf(Mail(MessageState.Ruled), new Classification { LabelPath = "Hub/Bản tin/Khác" }, null, false, true));
        Assert.Equal("b:resort-not-applied", Coverage.CauseOf(Mail(), null, null, true, true));
        Assert.Equal("c:waiting-review", Coverage.CauseOf(Mail(MessageState.AiQueued), null, AiJobState.NeedsReview, false, true));
        Assert.Equal("e:ai-off", Coverage.CauseOf(Mail(), null, null, false, false));
        Assert.Equal("d:code-like", Coverage.CauseOf(Mail(subject: "Your verification code"), null, null, false, true));
        Assert.Equal("g:NoMatch/no-job", Coverage.CauseOf(Mail(), null, null, false, true));
        Assert.Equal("g:user-removed", Coverage.CauseOf(Mail(), new Classification { Source = ClassificationSource.User }, AiJobState.Done, false, true));
    }

    [Fact]
    public void Classifier_SendsWhatThePersonChoseForTheDomainOnlyWhenThereIsSome()
    {
        Message Mail(string domain) => new() { AccountId = "a", GmailId = "g", LabelIdsJson = "[]", FromAddress = $"x@{domain}", FromDomain = domain, Subject = "Hi" };
        var input = Classifier.Input([Mail("shop.vn"), Mail("new.vn")], null,
            m => m.FromDomain == "shop.vn" ? new Dictionary<string, int> { [Categories.Orders] = 3 } : null);

        Assert.Contains("\"personChose\":{\"orders\":3}", input);
        Assert.Equal(1, input.Split("personChose").Length - 1);
    }

    [Theory]
    [InlineData("no-reply@grab.com", "Your Grab E-Receipt", "no-reply@grab.com", "Your Grab E-Receipt", true)]
    [InlineData("bank@x.vn", "Sao kê tháng 11/2026", "bank@x.vn", "Sao kê tháng 12/2026", true)]
    [InlineData("bank@x.vn", "Sao kê tháng 11/2026", "bank@x.vn", "Ưu đãi tháng 11", false)]
    [InlineData("a@x.vn", "Hello", "b@x.vn", "Hello", false)]
    public void SameKind_IsOneSenderAndOneSubjectWithoutItsNumbers(string fromA, string subjectA, string fromB, string subjectB, bool same) =>
        Assert.Equal(same, SameKind.KindOf(fromA, subjectA) == SameKind.KindOf(fromB, subjectB));

    [Theory]
    [InlineData(new[] { "Hoá đơn", "Hoá đơn", "Hoá đơn" }, "Hoá đơn")]
    [InlineData(new[] { "Hoá đơn", "Hoá đơn" }, null)]
    [InlineData(new[] { "Hoá đơn", "Hoá đơn", "Hoá đơn", "Hoá đơn", "Đơn hàng" }, "Hoá đơn")]
    [InlineData(new[] { "Hoá đơn", "Hoá đơn", "Hoá đơn", "Đơn hàng" }, null)]
    public void SameKind_SettlesOnThreeMailsAndEightyPercent(string[] filed, string? settled) =>
        Assert.Equal(settled, SameKind.Settled(filed));

    [Fact]
    public void Snippets_DecodeHtmlMaskCodesAndStayShort()
    {
        Assert.Equal("Mã của bạn là ••• &amp; hết hạn sau 5 phút", Snippets.Clean("Mã của bạn là 482913 &amp;amp; hết hạn sau 5 phút"));
        Assert.Equal("Số tiền 450,000 VND", Snippets.Clean("Số tiền 450,000 VND"));
        Assert.Equal("Mã G-••• cho someone1111@example.com", Snippets.Clean("Mã G-482913 cho someone1111@example.com"));
        Assert.Equal("", Snippets.Clean(null));
        Assert.Equal(Snippets.MaxLength, Snippets.Clean(new string('a', 500)).Length);
    }

    [Theory]
    [InlineData("Mã xác minh của bạn", true)]
    [InlineData("Your verification code", true)]
    [InlineData("OTP giao dịch", true)]
    [InlineData("Hoá đơn tháng 12", false)]
    public void Queue_KeepsOneTimeCodeMailAwayFromAi(string subject, bool code)
    {
        Assert.Equal(code, AiQueue.LooksLikeCode(subject));
    }

    [Fact]
    public void Gate_PassesOnlyWithNoToolNoMcpAndNoApiKey()
    {
        Assert.True(SafetyGate.Check(FakeClaude.GateOk).Passed);
        Assert.Equal(AiRunOutcome.GateFailed, SafetyGate.Check(FakeClaude.Gate("""["Bash"]""", "[]", "none")).Outcome);
        Assert.Equal(AiRunOutcome.GateFailed, SafetyGate.Check(FakeClaude.Gate("[]", """[{"name":"x"}]""", "none")).Outcome);
        Assert.Equal(AiRunOutcome.GateFailed, SafetyGate.Check(FakeClaude.Gate("[]", "[]", "ANTHROPIC_API_KEY")).Outcome);
        Assert.Equal(AiRunOutcome.NotLoggedIn,
            SafetyGate.Check(FakeClaude.Gate("[]", "[]", "none") + "\n" + """{"type":"result","is_error":true,"result":"Not logged in · Please run /login"}""").Outcome);
    }
}
