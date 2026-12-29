using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Tests;

internal sealed class FakeClaude : IClaudeRunner
{
    public string Name { get; init; } = "Claude";
    public string? ExecutablePath { get; set; } = "claude.exe";
    public string Model => "haiku";
    public string? Version { get; set; } = "2.1.339";
    public List<(IReadOnlyList<string> Args, string Stdin)> Calls { get; } = [];
    public string GateStdout { get; set; } = GateOk;
    // Classify answers: by default every email is a newsletter at 0.9.
    public Func<int, (string Key, double Confidence)> Answer { get; set; } = _ => ("newsletters", 0.9);
    public string? ClassifyStdout { get; set; }
    // What happens elsewhere in the app during the minutes a classify call takes.
    public Action? WhileClassifying { get; set; }

    public Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct)
    {
        Calls.Add((args, stdin));
        if (args.Contains("stream-json")) return Task.FromResult(Ok(GateStdout));
        WhileClassifying?.Invoke();
        var count = JsonDocument.Parse(stdin).RootElement.GetArrayLength();
        return Task.FromResult(Ok(ClassifyStdout ?? Items([.. Enumerable.Range(0, count).Select(Answer)])));
    }

    public Task<string?> GetVersionAsync(CancellationToken ct) => Task.FromResult(Version);

    public int ClassifyCalls => Calls.Count(c => !c.Args.Contains("stream-json"));

    public static ClaudeRunResult Ok(string stdout) => new(0, stdout, "", 1500, false);

    public static string Gate(string tools, string mcp, string keySource) =>
        $$"""{"type":"system","subtype":"init","tools":{{tools}},"mcp_servers":{{mcp}},"apiKeySource":"{{keySource}}"}""";

    public static readonly string GateOk = Gate("[]", "[]", "none") + "\n" + """{"type":"result","is_error":false,"result":"ok"}""";

    public static string Items(params (string Key, double Confidence)[] items) => JsonSerializer.Serialize(new
    {
        type = "result",
        is_error = false,
        structured_output = new
        {
            items = items.Select((item, i) => new { id = Classifier.IdAt(i), category = item.Key, action = "none", confidence = item.Confidence, reason = "lý do" }),
        },
    });
}

public sealed class AiRunnerTests : IDisposable
{
    private const string AccountId = "acct-1";

    private readonly SqliteTestDb _db = new();
    private readonly ManualClock _clock = new();
    private readonly FakeClaude _claude = new();
    private readonly AiActivity _activity = new();
    private AiOptions _options = AiOptions.Default with { BatchSize = 4 };

    public AiRunnerTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = AccountId, Email = "me@example.com", HistoryId = 100, ConnectedAtUtc = Now });
        db.AiStates.Single().Enabled = true;
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private DateTime Now => _clock.Now.UtcDateTime;

    [Fact]
    public async Task Tick_ChecksSafetyOnceThenSendsTheBatchAndKeepsEveryResultForReview()
    {
        await QueueAsync("Bản tin tuần", "Hoá đơn điện");
        _clock.Now += TimeSpan.FromMinutes(5);

        Assert.True(await TickAsync());
        Assert.True(await TickAsync());
        Assert.False(await TickAsync());

        Assert.Equal(2, _claude.Calls.Count);
        Assert.Contains("stream-json", _claude.Calls[0].Args);
        Assert.Contains("\"id\":\"m2\"", _claude.Calls[1].Stdin);
        await using var db = _db.Create();
        Assert.Equal("2.1.339", db.AiStates.Single().GatePassedVersion);
        Assert.Equal([AiRunOutcome.GatePassed, AiRunOutcome.Ok], await db.AiRuns.OrderBy(r => r.Id).Select(r => r.Outcome).ToListAsync());
        Assert.All(await db.AiJobs.ToListAsync(), j => Assert.Equal((AiJobState.NeedsReview, Categories.Newsletters, 0.9), (j.State, j.Category, j.Confidence)));
    }

    [Fact]
    public async Task Classify_WithAnotherModel_AsksThatModelAndRecordsIt()
    {
        var queued = await QueueAsync("Bản tin tuần");

        await using (var db = _db.Create())
            await AiRunner.ClassifyAsync(db, _claude, _options, RuleEngine.DefaultPaymentKeywords, new AiBatch([queued[0].JobId], "2.1.339"),
                _activity, _clock, NullLogger.Instance, CancellationToken.None, model: "sonnet");

        var args = _claude.Calls.Single().Args.ToList();
        Assert.Equal("sonnet", args[args.IndexOf("--model") + 1]);
        await using var check = _db.Create();
        Assert.Equal("sonnet", (await check.AiRuns.SingleAsync()).Model);
    }

    [Fact]
    public async Task SecondOpinion_LeavesAiOffAccountsAndTrashOut_AndStopsWhenPaused()
    {
        var queued = await QueueAsync("Bản tin", "Đã vào thùng rác");
        await using (var db = _db.Create())
        {
            db.Accounts.Add(new Account { Id = "acct-off", Email = "me@off.example", ConnectedAtUtc = Now, AiEnabled = false });
            var off = new Message { AccountId = "acct-off", GmailId = "g-off", LabelIdsJson = """["INBOX"]""", IsInbound = true, Subject = "x", State = MessageState.New };
            db.Messages.Add(off);
            await db.SaveChangesAsync();
            AiQueue.Add(db, off, AiPriority.New, Now);
            (await db.Messages.SingleAsync(m => m.Id == queued[1].MessageId)).LabelIdsJson = """["TRASH"]""";
            db.AiStates.Single().GatePassedVersion = "2.1.339";
            await db.SaveChangesAsync();
            await db.AiJobs.ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.NeedsReview));
        }

        await using var check = _db.Create();
        var (ids, gone) = await AiRunner.SecondOpinionPendingAsync(check, _options, CancellationToken.None);
        Assert.Equal([queued[0].JobId], ids);
        Assert.Equal([queued[1].JobId], gone);
        Assert.Null(await AiRunner.StopReasonAsync(check, _claude, _options, "2.1.339", _clock, CancellationToken.None));

        await check.AiStates.ExecuteUpdateAsync(s => s.SetProperty(a => a.PausedUntilUtc, Now.AddMinutes(10)));
        Assert.NotNull(await AiRunner.StopReasonAsync(check, _claude, _options, "2.1.339", _clock, CancellationToken.None));
        _claude.Version = "2.2.0";
        await check.AiStates.ExecuteUpdateAsync(s => s.SetProperty(a => a.PausedUntilUtc, (DateTime?)null));
        Assert.NotNull(await AiRunner.StopReasonAsync(check, _claude, _options, "2.1.339", _clock, CancellationToken.None));
    }

    [Fact]
    public async Task SecondOpinion_ClaimsOnlyMailStillWaiting_NotMailThePersonFiledMeanwhile()
    {
        var queued = await QueueAsync("Chờ duyệt", "Vừa duyệt", "Lỗi lần trước");
        await using (var db = _db.Create())
        {
            await db.AiJobs.Where(j => j.Id == queued[0].JobId).ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.NeedsReview));
            await db.AiJobs.Where(j => j.Id == queued[1].JobId).ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Done));
            await db.AiJobs.Where(j => j.Id == queued[2].JobId).ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Failed));
        }

        await using var check = _db.Create();
        var claimed = await AiRunner.ClaimForSecondOpinionAsync(check, [.. queued.Select(q => q.JobId)], CancellationToken.None);

        Assert.Equal([queued[0].JobId, queued[2].JobId], claimed.Order());
        Assert.Equal(AiJobState.Done, (await check.AiJobs.AsNoTracking().SingleAsync(j => j.Id == queued[1].JobId)).State);
    }

    [Fact]
    public async Task Tick_SwitchesAiOffWhenClaudeLoadsATool()
    {
        await QueueAsync("Bản tin");
        _claude.GateStdout = FakeClaude.Gate("""["Bash"]""", "[]", "none");

        await TickAsync();

        await using var db = _db.Create();
        var state = db.AiStates.Single();
        Assert.Equal((false, "Claude Code vẫn nạp tool."), (state.Enabled, state.PauseReason));
        Assert.Equal(0, _claude.ClassifyCalls);
    }

    [Fact]
    public async Task Tick_RunsTheCheckAgainWhenClaudeIsUpdated()
    {
        await PassGateAsync();
        _claude.Version = "2.1.400";
        await QueueAsync("Bản tin");
        _clock.Now += TimeSpan.FromMinutes(5);

        await TickAsync();

        Assert.Single(_claude.Calls, c => c.Args.Contains("stream-json"));
        await using var db = _db.Create();
        Assert.Equal("2.1.400", db.AiStates.Single().GatePassedVersion);
    }

    [Fact]
    public async Task Tick_WhenClaudeIsLoggedOut_PausesWithoutBlamingTheMail()
    {
        await PassGateAsync();
        await QueueAsync("Bản tin");
        _clock.Now += TimeSpan.FromMinutes(5);
        _claude.ClassifyStdout = """{"type":"result","is_error":true,"result":"Not logged in · Please run /login"}""";

        await TickAsync();
        Assert.False(await TickAsync());

        await using var db = _db.Create();
        var job = await db.AiJobs.SingleAsync();
        Assert.Equal((AiJobState.Queued, 0), (job.State, job.Attempts));
        var state = db.AiStates.Single();
        Assert.Equal((Now.AddMinutes(10), AiRunner.NotLoggedIn), (state.PausedUntilUtc, state.PauseReason));
    }

    [Fact]
    public async Task Tick_ABatchThatFails_ComesBackHalfAsBigAfterItsRetryTime()
    {
        await PassGateAsync();
        await QueueAsync("a", "b", "c", "d");
        _claude.ClassifyStdout = "not json";

        await TickAsync();
        Assert.False(await TickAsync());
        _clock.Now += TimeSpan.FromMinutes(1);
        _claude.ClassifyStdout = null;
        await TickAsync();

        await using var db = _db.Create();
        var jobs = await db.AiJobs.OrderBy(j => j.Id).ToListAsync();
        Assert.Equal([AiJobState.NeedsReview, AiJobState.NeedsReview, AiJobState.Queued, AiJobState.Queued], jobs.Select(j => j.State));
        Assert.All(jobs, j => Assert.Equal(1, j.Attempts));
    }

    [Fact]
    public async Task Tick_OnceTrusted_LabelsSureAnswersAndSendsUnsureOnesAndPaymentJunkToReview()
    {
        await PassGateAsync(reviewAll: false);
        await QueueAsync("Bản tin", "Có thể là rác", "Hoá đơn tiền điện");
        _clock.Now += TimeSpan.FromMinutes(5);
        _claude.Answer = i => i switch { 0 => ("newsletters", 0.9), 1 => ("junk", 0.5), _ => ("junk", 0.95) };

        await TickAsync();

        await using var db = _db.Create();
        Assert.Equal([AiJobState.Ready, AiJobState.NeedsReview, AiJobState.NeedsReview],
            await db.AiJobs.OrderBy(j => j.Id).Select(j => j.State).ToListAsync());
    }

    [Fact]
    public async Task Tick_LeavesMailTheUserFiledWhileItWaited()
    {
        await PassGateAsync();
        var (id, _) = (await QueueAsync("Bản tin"))[0];
        await using (var db = _db.Create())
        {
            db.Classifications.Add(new Classification { MessageId = id, Category = Categories.Work, Source = ClassificationSource.User, UpdatedAtUtc = Now });
            await db.SaveChangesAsync();
        }
        _clock.Now += TimeSpan.FromMinutes(5);

        await TickAsync();

        await using var check = _db.Create();
        Assert.Equal(AiJobState.Skipped, (await check.AiJobs.SingleAsync()).State);
        Assert.Equal(MessageState.NoMatch, (await check.Messages.SingleAsync()).State);
    }

    [Fact]
    public async Task Tick_MailARuleFiledDuringTheCall_KeepsItsState()
    {
        await PassGateAsync();
        var (id, _) = (await QueueAsync("Bản tin"))[0];
        _clock.Now += TimeSpan.FromMinutes(5);
        _claude.WhileClassifying = () =>
        {
            using var db = _db.Create();
            db.Classifications.Add(new Classification { MessageId = id, Category = Categories.Work, Source = ClassificationSource.Rule, UpdatedAtUtc = Now });
            db.Messages.Single(m => m.Id == id).State = MessageState.Ruled;
            db.SaveChanges();
        };

        await TickAsync();

        await using var check = _db.Create();
        Assert.Equal(AiJobState.Skipped, (await check.AiJobs.SingleAsync()).State);
        Assert.Equal(MessageState.Ruled, (await check.Messages.SingleAsync()).State);
    }

    [Fact]
    public async Task Tick_StopsCallingAtTheDailyCap()
    {
        _options = _options with { DailyCalls = 1 };
        await PassGateAsync();
        await QueueAsync("Bản tin");
        _clock.Now += TimeSpan.FromMinutes(5);

        Assert.False(await TickAsync());
        Assert.Equal(0, _claude.ClassifyCalls);
    }

    [Fact]
    public async Task Tick_FilesASettledKindWithoutClaudeAndShowsClaudeHowTheSenderIsFiled()
    {
        await PassGateAsync(reviewAll: false);
        await using (var db = _db.Create())
        {
            for (var i = 1; i <= 3; i++)
            {
                var filed = new Message
                {
                    AccountId = AccountId, GmailId = $"old{i}", LabelIdsJson = "[]", IsInbound = true, FromAddress = "news@shop.example",
                    Subject = $"Biên nhận đơn {i}", State = MessageState.Ruled,
                };
                db.Messages.Add(filed);
                await db.SaveChangesAsync();
                db.Classifications.Add(new Classification { MessageId = filed.Id, Category = Categories.Bills, Source = ClassificationSource.Ai });
            }
            await db.SaveChangesAsync();
        }
        await QueueAsync("Biên nhận đơn 4", "Bản tin tuần");
        _clock.Now += TimeSpan.FromMinutes(5);

        Assert.True(await TickAsync());

        var stdin = Assert.Single(_claude.Calls).Stdin;
        Assert.Equal(1, JsonDocument.Parse(stdin).RootElement.GetArrayLength());
        Assert.Contains("Bản tin tuần", stdin);
        Assert.Contains("\"filedBefore\":{\"bills\":3}", stdin);
        await using var check = _db.Create();
        var jobs = await check.AiJobs.Join(check.Messages, j => j.MessageId, m => m.Id, (j, m) => new { m.Subject, j.State, j.Category, j.Model })
            .ToDictionaryAsync(j => j.Subject!);
        Assert.Equal((AiJobState.Ready, Categories.Bills, SameKind.Model), (jobs["Biên nhận đơn 4"].State, jobs["Biên nhận đơn 4"].Category, jobs["Biên nhận đơn 4"].Model));
        Assert.Equal((Categories.Newsletters, "haiku"), (jobs["Bản tin tuần"].Category, jobs["Bản tin tuần"].Model));
        Assert.Equal(1, (await check.AiRuns.SingleAsync(r => r.Outcome == AiRunOutcome.Ok)).Items);
    }

    [Fact]
    public async Task FailureAfterTheClaudeCall_StillCountsTheCall_AndTheRequeueCountsAnAttempt()
    {
        var queued = await QueueAsync("Khuyến mãi lớn");
        await using (var db = _db.Create())
        {
            db.AiStates.Single().ReviewAll = false;
            await db.SaveChangesAsync();
            await db.AiJobs.ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Running));
        }
        _claude.Answer = _ => ("junk", 0.99);

        // No payment keywords: the sure-enough check throws after claude has answered.
        await using (var db = _db.Create())
            await Assert.ThrowsAsync<ArgumentNullException>(() => AiRunner.ClassifyAsync(db, _claude, _options, null!,
                new AiBatch([queued[0].JobId], "2.1.339"), _activity, _clock, NullLogger.Instance, CancellationToken.None));

        await using (var db = _db.Create())
        {
            Assert.Equal(1, await AiRunner.CallsTodayAsync(db, _clock, CancellationToken.None));
            await AiRunner.RequeueAfterFailureAsync(db, [queued[0].JobId], "lỗi", Now, CancellationToken.None);
        }
        await using var check = _db.Create();
        var job = await check.AiJobs.SingleAsync();
        Assert.Equal((AiJobState.Queued, 1, (DateTime?)(Now + TimeSpan.FromMinutes(1))), (job.State, job.Attempts, job.NextAttemptAtUtc));
    }

    [Fact]
    public async Task RequeueAfterFailure_GivesUpAfterMaxAttempts()
    {
        var queued = await QueueAsync("Bản tin");
        for (var i = 0; i < AiRunner.MaxAttempts; i++)
        {
            await using var db = _db.Create();
            await db.AiJobs.ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Running));
            await AiRunner.RequeueAfterFailureAsync(db, [queued[0].JobId], "lỗi", Now, CancellationToken.None);
        }

        await using var check = _db.Create();
        var job = await check.AiJobs.SingleAsync();
        Assert.Equal((AiJobState.Failed, AiRunner.MaxAttempts), (job.State, job.Attempts));
    }

    [Fact]
    public async Task AfterRestart_SecondOpinionGoesBackToReview_NewMailGoesBackToTheQueue()
    {
        var queued = await QueueAsync("Mới", "Đang chấm lại", "Từng lỗi");
        await using (var db = _db.Create())
        {
            var jobs = await db.AiJobs.ToDictionaryAsync(j => j.Id);
            jobs[queued[1].JobId].Category = Categories.Newsletters;
            jobs[queued[1].JobId].FinishedAtUtc = Now;
            jobs[queued[2].JobId].FinishedAtUtc = Now;
            foreach (var job in jobs.Values) job.State = AiJobState.Running;
            await db.SaveChangesAsync();

            Assert.Equal(3, await AiRunner.ReleaseAfterRestartAsync(db, CancellationToken.None));
        }

        await using var check = _db.Create();
        var states = await check.AiJobs.ToDictionaryAsync(j => j.Id, j => j.State);
        Assert.Equal((AiJobState.Queued, AiJobState.NeedsReview, AiJobState.Failed),
            (states[queued[0].JobId], states[queued[1].JobId], states[queued[2].JobId]));
    }

    private async Task PassGateAsync(bool reviewAll = true)
    {
        await using var db = _db.Create();
        var state = db.AiStates.Single();
        (state.GatePassedVersion, state.ReviewAll) = (_claude.Version, reviewAll);
        db.AiRuns.Add(new AiRun { StartedAtUtc = Now, Outcome = AiRunOutcome.GatePassed });
        await db.SaveChangesAsync();
    }

    private async Task<List<(long MessageId, long JobId)>> QueueAsync(params string[] subjects)
    {
        await using var db = _db.Create();
        var messages = subjects.Select((s, i) => new Message
        {
            AccountId = AccountId, GmailId = $"g{Guid.NewGuid():N}", LabelIdsJson = """["INBOX"]""", IsInbound = true,
            FromAddress = "news@shop.example", FromDomain = "shop.example", Subject = s, Snippet = "đoạn trích", InternalDateUtc = Now,
            State = MessageState.New,
        }).ToList();
        db.Messages.AddRange(messages);
        await db.SaveChangesAsync();
        foreach (var message in messages) AiQueue.Add(db, message, AiPriority.New, Now);
        await db.SaveChangesAsync();
        var jobs = await db.AiJobs.ToDictionaryAsync(j => j.MessageId, j => j.Id);
        return [.. messages.Select(m => (m.Id, jobs[m.Id]))];
    }

    private async Task<bool> TickAsync()
    {
        await using var db = _db.Create();
        return await AiRunner.TickAsync(db, _claude, _options, RuleEngine.DefaultPaymentKeywords, _activity, _clock, NullLogger.Instance, CancellationToken.None);
    }
}
