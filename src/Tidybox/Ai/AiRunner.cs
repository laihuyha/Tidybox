using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Ai;

// Read by the status endpoint while claude calls are in flight.
public sealed class AiActivity
{
    private int _running;
    public bool Running => Volatile.Read(ref _running) > 0;
    public void Enter() => Interlocked.Increment(ref _running);
    public void Exit() => Interlocked.Decrement(ref _running);
}

// Runner: the AI whose safety check passed for this batch; its mail goes to no other.
public sealed record AiBatch(IReadOnlyList<long> JobIds, string Version, IClaudeRunner? Runner = null);

public static class AiRunner
{
    public const int MaxAttempts = 5;
    public const string NotLoggedIn =
        "Claude Code chưa đăng nhập cho Tidybox: bấm Đăng nhập Claude ngay bên dưới.";

    private static readonly TimeSpan ShortPause = TimeSpan.FromMinutes(10), LimitPause = TimeSpan.FromHours(1);
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10)];

    // One whole round, for a single caller. True when it did something worth going round again for at once.
    public static async Task<bool> TickAsync(
        TidyboxDb db, IClaudeRunner claude, AiOptions options, IReadOnlyList<string> paymentKeywords, AiActivity activity,
        TimeProvider clock, ILogger log, CancellationToken ct)
    {
        var (worked, batch) = await ClaimAsync(db, claude, options, activity, 0, clock, log, ct);
        if (batch is null) return worked;
        await ClassifyAsync(db, claude, options, paymentKeywords, batch, activity, clock, log, ct);
        return true;
    }

    // Checks, the safety gate, and taking one batch out of the queue (marked Running, so a parallel claim skips it).
    public static async Task<(bool Worked, AiBatch? Batch)> ClaimAsync(
        TidyboxDb db, IClaudeRunner claude, AiOptions options, AiActivity activity, int inFlight, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await db.AiStates.SingleAsync(s => s.Id == AiState.SingleId, ct);
        if (!state.Enabled || state.PausedUntilUtc > now) return (false, null);
        var calls = await CallsTodayAsync(db, clock, ct) + inFlight;
        if (calls >= options.DailyCalls) return (false, null);

        var current = claude.Current;
        var version = current.ExecutablePath is null ? null : await current.GetVersionAsync(ct);
        if (version is null)
        {
            if (claude.Report(current, AiRunOutcome.GateFailed)) return (true, null);
            Pause(state, now, ShortPause, current.Name == "Claude"
                ? "Không chạy được claude.exe. Kiểm Ai:ClaudePath ở Máy này."
                : $"Không chạy được {current.Tool}. Cài lại ở mục Thứ tự ưu tiên.");
            await db.SaveChangesAsync(ct);
            return (false, null);
        }
        if (version != state.GatePassedVersion)
            return inFlight > 0 ? (false, null) : (await RunGateAsync(db, claude, current, state, version, activity, clock, log, ct), null);

        var ids = await PickAsync(db, options, calls, now, ct);
        if (ids.Count == 0) return (false, null);
        await db.AiJobs.Where(j => EF.Parameter(ids).Contains(j.Id)).ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Running), ct);
        return (true, new AiBatch(ids, version, current));
    }

    public static async Task<int> CallsTodayAsync(TidyboxDb db, TimeProvider clock, CancellationToken ct)
    {
        var since = TimeZoneInfo.ConvertTimeToUtc(clock.GetLocalNow().Date, clock.LocalTimeZone);
        return await db.AiRuns.CountAsync(r => r.StartedAtUtc >= since, ct);
    }

    // What ClaimAsync checks, for calls made outside the worker: null when one more call may go out now.
    public static async Task<string?> StopReasonAsync(
        TidyboxDb db, IClaudeRunner claude, AiOptions options, string? version, TimeProvider clock, CancellationToken ct)
    {
        var state = await db.AiStates.AsNoTracking().SingleAsync(s => s.Id == AiState.SingleId, ct);
        if (!state.Enabled) return "AI đang tắt.";
        if (state.PausedUntilUtc > clock.GetUtcNow().UtcDateTime) return state.PauseReason ?? "AI đang tạm dừng.";
        var current = await claude.GetVersionAsync(ct);
        if (current is null || current != version || current != state.GatePassedVersion) return "Claude Code chưa qua kiểm an toàn ở phiên bản này.";
        if (await CallsTodayAsync(db, clock, ct) >= options.DailyCalls) return $"Đã tới trần {options.DailyCalls} lần gọi hôm nay.";
        return null;
    }

    // Review mail of accounts with the AI on, split into mail still in the mailbox and mail since moved to trash or spam.
    public static async Task<(List<long> Ids, List<long> Gone)> SecondOpinionPendingAsync(TidyboxDb db, AiOptions options, CancellationToken ct)
    {
        var off = (await db.Accounts.AsNoTracking().ToListAsync(ct)).Where(a => !options.IsOn(a)).Select(a => a.Id).ToList();
        var pending = await db.AiJobs.Where(j => j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed)
            .Join(db.Messages.Where(m => !EF.Parameter(off).Contains(m.AccountId)), j => j.MessageId, m => m.Id, (j, m) => new { j.Id, m.LabelIdsJson })
            .ToListAsync(ct);
        var gone = pending.Where(p => p.LabelIdsJson.Contains("\"TRASH\"") || p.LabelIdsJson.Contains("\"SPAM\"")).Select(p => p.Id).ToList();
        return ([.. pending.Select(p => p.Id).Except(gone)], gone);
    }

    // Only jobs still waiting move: one the person filed or skipped since the read keeps their choice.
    // Running keeps the worker's own picks off them until each batch is recorded.
    public static async Task<List<long>> ClaimForSecondOpinionAsync(TidyboxDb db, List<long> ids, CancellationToken ct)
    {
        await db.AiJobs.Where(j => EF.Parameter(ids).Contains(j.Id) && (j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Running), ct);
        return await db.AiJobs.Where(j => EF.Parameter(ids).Contains(j.Id) && j.State == AiJobState.Running).Select(j => j.Id).ToListAsync(ct);
    }

    private static async Task<bool> RunGateAsync(
        TidyboxDb db, IClaudeRunner claude, IClaudeRunner current, AiState state, string version, AiActivity activity, TimeProvider clock, ILogger log,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (current.PolicyFound() is { } policy)
        {
            if (claude.Report(current, AiRunOutcome.GateFailed)) return true;
            Disable(state, policy);
            await db.SaveChangesAsync(ct);
            log.LogWarning("AI switched off: {Reason}", policy);
            return true;
        }

        var run = await RunClaudeAsync(current, ClaudeCli.BuildArgs(current.Model, SafetyGate.SystemPrompt, null, streamEvents: true), SafetyGate.Prompt, activity, ct);
        var gate = run.TimedOut ? new GateResult(AiRunOutcome.Timeout, "Kiểm an toàn quá thời gian chờ.") : current.CheckGate(run);
        db.AiRuns.Add(new AiRun { StartedAtUtc = now, DurationMs = run.DurationMs, Outcome = gate.Outcome, CliVersion = version, Model = current.Model });
        var takenOver = claude.Report(current, gate.Outcome);
        switch (gate.Outcome)
        {
            case AiRunOutcome.GatePassed:
                (state.GatePassedVersion, state.PausedUntilUtc, state.PauseReason) = (version, null, null);
                log.LogInformation("AI safety check passed for {Name} {Version}", current.Name, version);
                break;
            case var _ when takenOver:
                log.LogWarning("{Name} did not pass the safety check ({Outcome}): {Reason}", current.Name, gate.Outcome, gate.Reason);
                break;
            case AiRunOutcome.GateFailed:
                Disable(state, gate.Reason ?? "Kiểm an toàn không đạt.");
                log.LogWarning("AI switched off: safety check failed for {Name} {Version}: {Reason}", current.Name, version, gate.Reason);
                break;
            default:
                Pause(state, now, gate.Outcome == AiRunOutcome.LimitHit ? LimitPause : ShortPause, ReasonOf(gate.Outcome, current.Name));
                break;
        }
        await db.SaveChangesAsync(CancellationToken.None);
        return true;
    }

    private static async Task<IReadOnlyList<long>> PickAsync(TidyboxDb db, AiOptions options, int callsToday, DateTime now, CancellationToken ct)
    {
        var off = (await db.Accounts.AsNoTracking().ToListAsync(ct)).Where(a => !options.IsOn(a)).Select(a => a.Id).ToList();
        // ponytail: mail stored before Phase 3 goes without a snippet (sender and subject only); fetch snippets first if accuracy needs it.
        var queued = await db.AiJobs.Where(j => j.State == AiJobState.Queued)
            .Join(db.Messages.Where(m => !EF.Parameter(off).Contains(m.AccountId)), j => j.MessageId, m => m.Id, (j, _) => j)
            .Select(j => new AiCandidate(j.Id, j.Priority, j.EnqueuedAtUtc, j.Attempts, j.NextAttemptAtUtc))
            .ToListAsync(ct);
        return AiBatchPicker.Pick(queued, callsToday, options, now);
    }

    // model: another model than the configured one, for a second opinion on what waits for review (D14).
    public static async Task ClassifyAsync(
        TidyboxDb db, IClaudeRunner claude, AiOptions options, IReadOnlyList<string> paymentKeywords, AiBatch batch,
        AiActivity activity, TimeProvider clock, ILogger log, CancellationToken ct, string? model = null)
    {
        var runner = batch.Runner ?? claude.Current;
        model ??= runner.Model;
        var found = await db.AiJobs.Where(j => EF.Parameter(batch.JobIds).Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        // A job goes with its message when the mail is deleted mid-call.
        var jobs = batch.JobIds.Where(found.ContainsKey).Select(id => found[id]).ToList();
        if (jobs.Count == 0) return;
        var messageIds = jobs.Select(j => j.MessageId).ToList();
        // Not tracked: the call takes minutes, and a rule or the user may change the message meanwhile.
        var stored = await db.Messages.AsNoTracking().Where(m => EF.Parameter(messageIds).Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var messages = jobs.Select(j => stored[j.MessageId]).ToList();

        // A kind that has settled is filed like the rest of it without asking the model; the model sees how the sender is filed.
        var index = new KindIndex(await SameKind.FiledAsync(db, [.. messages.Select(m => m.FromAddress).OfType<string>().Distinct()], ct));
        var decided = new List<Decision>();
        var ask = new List<(AiJob Job, Message Message)>();
        foreach (var (job, message) in jobs.Zip(messages))
        {
            var (category, count) = message.FromAddress is { } sender ? index.Settled(message.Id, SameKind.KindOf(sender, message.Subject)) : (null, 0);
            if (category is null) ask.Add((job, message));
            else decided.Add(new(job, message, new ClassifyItem("", category, "none", 1, SameKind.ReasonFor(count, category)), SameKind.Model));
        }

        var result = new ClassifyResult(AiRunOutcome.Ok, [], null);
        if (ask.Count > 0)
        {
            var started = clock.GetUtcNow().UtcDateTime;
            var asked = ask.Select(a => a.Message).ToList();
            var args = ClaudeCli.BuildArgs(model, Classifier.SystemPrompt, Classifier.Schema, streamEvents: false);
            var chosen = await Examples.ByDomainAsync(db, [.. asked.Select(m => m.FromDomain).OfType<string>().Distinct()], ct);
            var input = Classifier.Input(asked, m => m.FromAddress is { } s ? index.SenderGroups(m.Id, s) : null,
                m => m.FromDomain is { } d ? chosen.GetValueOrDefault(d) : null);
            var run = await RunClaudeAsync(runner, args, input, activity, ct);
            result = Classifier.Read(run, asked.Count);
            db.AiRuns.Add(new AiRun
            {
                StartedAtUtc = started, DurationMs = run.DurationMs, Items = asked.Count, Outcome = result.Outcome, CliVersion = batch.Version, Model = model,
            });
            // Saved at once: a failure past this point must not hide the call from the daily cap.
            await db.SaveChangesAsync(CancellationToken.None);
        }
        var takenOver = ask.Count > 0 && claude.Report(runner, result.Outcome);
        var now = clock.GetUtcNow().UtcDateTime;
        var state = await db.AiStates.SingleAsync(s => s.Id == AiState.SingleId, CancellationToken.None);

        switch (result.Outcome)
        {
            case AiRunOutcome.Ok:
                var byId = result.Items.ToDictionary(i => i.Id);
                decided.AddRange(ask.Select((a, i) => new Decision(a.Job, a.Message, byId[Classifier.IdAt(i)], model)));
                if (ask.Count > 0 && state.PausedUntilUtc <= now) (state.PausedUntilUtc, state.PauseReason) = (null, null);
                break;
            case AiRunOutcome.NotLoggedIn or AiRunOutcome.LimitHit:
                // The plan or the login is at fault, not the mail: nothing counts against the batch.
                foreach (var (job, _) in ask) job.State = AiJobState.Queued;
                if (!takenOver) Pause(state, now, result.Outcome == AiRunOutcome.LimitHit ? LimitPause : ShortPause, ReasonOf(result.Outcome, runner.Name));
                log.LogWarning("AI {What} ({Outcome}): {Text}", takenOver ? "handed over" : "paused", result.Outcome, result.Error);
                break;
            default:
                foreach (var (job, _) in ask) Retry(job, result.Error, now);
                log.LogWarning("AI batch of {Count} failed ({Outcome}): {Error}", ask.Count, result.Outcome, result.Error);
                break;
        }
        await RecordAsync(db, decided, state, options, paymentKeywords, now);
        await db.SaveChangesAsync(CancellationToken.None);
        // Item.Reason is the model's words and may quote the mail; only the category key and confidence go to the log.
        foreach (var d in decided)
            log.LogDebug("AI: message {MessageId} -> {Category} at {Confidence} ({Model})", d.Message.Id, d.Item.Category, d.Item.Confidence, d.Model);
        log.LogInformation("AI batch of {Count} ({Model}): {Asked} asked, {SameKind} filed by same kind, {Decided} decided, outcome {Outcome}",
            jobs.Count, model, ask.Count, jobs.Count - ask.Count, decided.Count, result.Outcome);
    }

    private sealed record Decision(AiJob Job, Message Message, ClassifyItem Item, string Model);

    private static async Task RecordAsync(
        TidyboxDb db, IReadOnlyList<Decision> decided, AiState state, AiOptions options, IReadOnlyList<string> paymentKeywords, DateTime now)
    {
        if (decided.Count == 0) return;
        var messageIds = decided.Select(d => d.Message.Id).ToList();
        var classifications = await db.Classifications.AsNoTracking()
            .Where(c => EF.Parameter(messageIds).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, CancellationToken.None);
        var filedElsewhere = new List<long>();
        foreach (var (job, message, item, model) in decided)
        {
            (job.Category, job.Confidence, job.Action, job.Reason, job.Model, job.Error, job.FinishedAtUtc) =
                (item.Category, item.Confidence, item.Action, item.Reason, model, null, now);
            var classification = classifications.GetValueOrDefault(message.Id);
            // The user, or a rule applied by hand, filed it while it waited.
            if (classification is not null && (classification.Source == ClassificationSource.User
                || classification is { Category: not null, Source: not ClassificationSource.Ai }))
            {
                job.State = AiJobState.Skipped;
                filedElsewhere.Add(message.Id);
                continue;
            }
            // A rerun that agrees with what the AI filed before: nothing to change.
            if (classification?.Category == item.Category)
            {
                job.State = AiJobState.Done;
                continue;
            }
            job.State = state.ReviewAll || !IsSure(message, item.Category, item.Confidence, options, paymentKeywords)
                ? AiJobState.NeedsReview
                : AiJobState.Ready;
        }
        if (filedElsewhere.Count > 0)
            await db.Messages.Where(m => EF.Parameter(filedElsewhere).Contains(m.Id) && m.State == MessageState.AiQueued)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.State, MessageState.NoMatch), CancellationToken.None);
    }

    // D15 and D16: sure enough, and never payment mail put in junk or ads on the model's word alone.
    public static bool IsSure(Message message, string category, double confidence, AiOptions options, IReadOnlyList<string> paymentKeywords) =>
        confidence >= options.AutoApplyMinConfidence
        && !(category is Categories.Junk or Categories.Promotions && RuleEngine.IsPayment(MailFacts.Of(message), paymentKeywords));

    // A job left Running by the last stop goes back to where it came from. One that had an answer before was in a
    // second opinion: it returns to review (or to Failed); only mail never answered goes to the queue again.
    public static async Task<int> ReleaseAfterRestartAsync(TidyboxDb db, CancellationToken ct)
    {
        var running = db.AiJobs.Where(j => j.State == AiJobState.Running);
        var toReview = await running.Where(j => j.FinishedAtUtc != null && j.Category != null)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.NeedsReview), ct);
        var toFailed = await running.Where(j => j.FinishedAtUtc != null && j.Category == null)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Failed), ct);
        var toQueue = await running.ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.Queued), ct);
        return toReview + toFailed + toQueue;
    }

    // A batch that failed past the claude call goes back with an attempt counted, so a fault that repeats cannot loop.
    public static async Task RequeueAfterFailureAsync(TidyboxDb db, IReadOnlyList<long> jobIds, string error, DateTime now, CancellationToken ct)
    {
        var jobs = await db.AiJobs.Where(j => EF.Parameter(jobIds).Contains(j.Id) && j.State == AiJobState.Running).ToListAsync(ct);
        foreach (var job in jobs) Retry(job, error, now);
        await db.SaveChangesAsync(ct);
    }

    private static void Retry(AiJob job, string? error, DateTime now)
    {
        job.Attempts++;
        job.Error = error;
        if (job.Attempts >= MaxAttempts)
        {
            (job.State, job.FinishedAtUtc) = (AiJobState.Failed, now);
            return;
        }
        (job.State, job.NextAttemptAtUtc) = (AiJobState.Queued, now + Backoff[Math.Min(job.Attempts, Backoff.Length) - 1]);
    }

    private static async Task<ClaudeRunResult> RunClaudeAsync(IClaudeRunner claude, IReadOnlyList<string> args, string stdin, AiActivity activity, CancellationToken ct)
    {
        activity.Enter();
        try
        {
            return await claude.RunAsync(args, stdin, ct);
        }
        finally
        {
            activity.Exit();
        }
    }

    private static string ReasonOf(AiRunOutcome outcome, string name) => outcome switch
    {
        AiRunOutcome.NotLoggedIn => name == "Claude" ? NotLoggedIn : $"{name} chưa đăng nhập: bấm Đăng nhập ở mục Thứ tự ưu tiên.",
        AiRunOutcome.LimitHit => $"Gói {name} đã hết hạn mức, Tidybox thử lại sau 1 giờ.",
        AiRunOutcome.Timeout => $"{name} không trả lời kịp, Tidybox thử lại sau 10 phút.",
        _ => $"{name} lỗi, Tidybox thử lại sau 10 phút.",
    };

    private static void Pause(AiState state, DateTime now, TimeSpan span, string reason) =>
        (state.PausedUntilUtc, state.PauseReason) = (now + span, reason);

    private static void Disable(AiState state, string reason) =>
        (state.Enabled, state.PausedUntilUtc, state.PauseReason) = (false, null, reason);
}
