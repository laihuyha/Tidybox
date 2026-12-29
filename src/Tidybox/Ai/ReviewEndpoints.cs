using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Ai;

public static class ReviewEndpoints
{
    public const string FailedFilter = "__failed";
    private const int DefaultTake = 100, MaxTake = 500, MaxBatch = 1000;

    public sealed record ReviewApplyInput(ReviewPick[]? Items);
    public sealed record ReviewSkipInput(long[]? JobIds);
    public sealed record AutoInput(bool? Enabled);
    public sealed record SecondOpinionInput(string? Model);

    private static readonly string[] Models = ["sonnet", "opus"];
    private static int _secondOpinionRunning;

    public static void MapReviewEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/review").AddEndpointFilter<Tidybox.Logging.UserActionFilter>();
        api.MapGet("/", ListAsync);
        api.MapPost("/apply", ApplyAsync);
        api.MapPost("/skip", SkipAsync);
        api.MapPost("/auto", SetAutoAsync);
        api.MapGet("/second-opinion", SecondOpinionInfoAsync);
        api.MapPost("/second-opinion", SecondOpinionAsync);
    }

    private static async Task<IResult> SecondOpinionInfoAsync(
        IDbContextFactory<TidyboxDb> dbFactory, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var options = AiOptions.FromConfig(config);
        var (ids, gone) = await AiRunner.SecondOpinionPendingAsync(db, options, ct);
        var callsLeft = Math.Max(0, options.DailyCalls - await AiRunner.CallsTodayAsync(db, clock, ct));
        return Results.Ok(new
        {
            running = Volatile.Read(ref _secondOpinionRunning) == 1, model = Models[0], jobs = ids.Count,
            calls = (ids.Count + options.BatchSize - 1) / options.BatchSize, gone = gone.Count, callsLeft,
        });
    }

    // D14: what waits for review goes once more through a stronger model, with the same prompt and the person's own choices.
    // What it is sure of becomes Ready and is labelled like any sure answer; the rest stays here with the new suggestion.
    // Mail since moved to trash or spam leaves the list. Runs in the background; progress shows on the AI card.
    private static async Task<IResult> SecondOpinionAsync(
        SecondOpinionInput? input, IDbContextFactory<TidyboxDb> dbFactory, IClaudeRunner claude, AiActivity activity, IConfiguration config,
        TimeProvider clock, ILoggerFactory loggers, IHostApplicationLifetime life, CancellationToken ct)
    {
        var model = input?.Model is { Length: > 0 } asked ? asked : Models[0];
        if (!Models.Contains(model)) return Bad("Model không hợp lệ.");
        // The models are Claude's: another AI standing in for it cannot run them.
        var runner = claude.Current;
        if (runner is not { Name: "Claude" }) return Conflict($"{runner.Name} đang xử lý thay Claude, thử lại khi Claude chạy lại.");
        if (Interlocked.CompareExchange(ref _secondOpinionRunning, 1, 0) != 0) return Conflict("Đang chấm lại, chờ lượt này xong.");
        var started = false;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var options = AiOptions.FromConfig(config);
            var version = await claude.GetVersionAsync(ct);
            if (await AiRunner.StopReasonAsync(db, claude, options, version, clock, ct) is { } stop) return Conflict(stop);

            var (ids, gone) = await AiRunner.SecondOpinionPendingAsync(db, options, ct);
            var calls = (ids.Count + options.BatchSize - 1) / options.BatchSize;
            if (await AiRunner.CallsTodayAsync(db, clock, ct) + calls > options.DailyCalls)
                return Conflict($"Cần {calls} lần gọi, vượt trần {options.DailyCalls} lần mỗi ngày.");
            var skipped = gone.Count == 0 ? 0 : await AiApply.SkipAsync(db, gone, clock.GetUtcNow().UtcDateTime, ct);
            if (ids.Count == 0) return Results.Ok(new { model, jobs = 0, calls = 0, skipped });

            var claimed = await AiRunner.ClaimForSecondOpinionAsync(db, ids, ct);
            var batches = claimed.Chunk(options.BatchSize).ToList();
            var run = new SecondOpinionRun(batches, model, version!, options, RuleOptions.FromConfig(config).PaymentKeywords, runner);
            started = true;
            _ = Task.Run(() => RunSecondOpinionAsync(run, dbFactory, claude, activity, clock, loggers.CreateLogger(typeof(AiRunner)), life.ApplicationStopping),
                CancellationToken.None);
            return Results.Accepted(value: new { model, jobs = claimed.Count, calls = batches.Count, skipped });
        }
        finally
        {
            if (!started) Interlocked.Exchange(ref _secondOpinionRunning, 0);
        }
    }

    private sealed record SecondOpinionRun(List<long[]> Batches, string Model, string Version, AiOptions Options, IReadOnlyList<string> PaymentKeywords,
        IClaudeRunner Runner);

    private static async Task RunSecondOpinionAsync(
        SecondOpinionRun run, IDbContextFactory<TidyboxDb> dbFactory, IClaudeRunner claude, AiActivity activity, TimeProvider clock, ILogger log,
        CancellationToken stopping)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = run.Options.Concurrency, CancellationToken = stop.Token };
        string? stoppedBy = null;
        try
        {
            await Parallel.ForEachAsync(run.Batches, parallel, async (batch, token) =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(token);
                // ponytail: checked per batch, so parallel batches can pass the daily cap by up to Ai:Concurrency calls.
                if (await AiRunner.StopReasonAsync(db, claude, run.Options, run.Version, clock, token) is { } reason)
                {
                    stoppedBy = reason;
                    await stop.CancelAsync();
                    return;
                }
                try
                {
                    await AiRunner.ClassifyAsync(db, claude, run.Options, run.PaymentKeywords, new AiBatch(batch, run.Version, run.Runner), activity, clock, log, token, run.Model);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Second opinion by {Model}: a batch of {Count} failed; its mail goes back to review", run.Model, batch.Length);
                }
            });
        }
        catch (OperationCanceledException)
        {
            log.LogInformation("Second opinion by {Model} stopped early: {Reason}", run.Model, stoppedBy ?? "app stopping");
        }
        // Runs on its own task: nothing else would ever see this.
        catch (Exception ex)
        {
            log.LogError(ex, "Second opinion by {Model} stopped by an error", run.Model);
        }
        finally
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
                var all = run.Batches.SelectMany(b => b).ToList();
                var back = await db.AiJobs.Where(j => EF.Parameter(all).Contains(j.Id) && j.State == AiJobState.Running)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.NeedsReview), CancellationToken.None);
                log.LogInformation("Second opinion by {Model}: {Batches} batches done, {Back} messages back to review", run.Model, run.Batches.Count, back);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Second opinion by {Model}: could not put its mail back to review; the next start does it", run.Model);
            }
            finally
            {
                Interlocked.Exchange(ref _secondOpinionRunning, 0);
            }
        }
    }

    private static async Task<IResult> ListAsync(
        string? category, string? accountId, int? take, IDbContextFactory<TidyboxDb> dbFactory, IConfiguration config, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var options = AiOptions.FromConfig(config);
        var state = await db.AiStates.AsNoTracking().SingleAsync(s => s.Id == AiState.SingleId, ct);
        var pending = db.AiJobs.Where(j => j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed)
            .Join(db.Messages, j => j.MessageId, m => m.Id, (j, m) => new { Job = j, Message = m });

        var all = await pending.Select(p => new { p.Job.Category, p.Message.AccountId }).ToListAsync(ct);
        var facets = all.GroupBy(p => p.Category).Select(g => new { category = g.Key, count = g.Count() }).OrderByDescending(g => g.count);

        if (!string.IsNullOrEmpty(accountId)) pending = pending.Where(p => p.Message.AccountId == accountId);
        if (category == FailedFilter) pending = pending.Where(p => p.Job.Category == null);
        else if (!string.IsNullOrEmpty(category)) pending = pending.Where(p => p.Job.Category == category);
        var shown = await pending.CountAsync(ct);
        var items = await pending.OrderByDescending(p => p.Message.InternalDateUtc).ThenByDescending(p => p.Job.Id)
            .Take(Math.Clamp(take ?? DefaultTake, 1, MaxTake))
            .Select(p => new
            {
                jobId = p.Job.Id, p.Message.AccountId, p.Message.GmailId, receivedUtc = p.Message.InternalDateUtc, from = p.Message.FromAddress,
                p.Message.Subject, p.Message.Snippet, p.Job.Category, p.Job.Confidence,
                // A label Gmail refused waits here with why, in place of the model's reason.
                Reason = p.Job.State == AiJobState.NeedsReview && p.Job.Error != null ? p.Job.Error : p.Job.Reason,
                failed = p.Job.State == AiJobState.Failed,
                refused = p.Job.State == AiJobState.NeedsReview && p.Job.Error != null,
                current = db.Classifications.Where(c => c.MessageId == p.Message.Id).Select(c => c.Category).FirstOrDefault(),
            })
            .ToListAsync(ct);

        var reviewed = await db.AiJobs.Where(j => j.ReviewedCategory != null && j.Category != null)
            .Select(j => new { j.Model, Agreed = j.ReviewedCategory == j.Category }).ToListAsync(ct);
        return Results.Ok(new
        {
            state.ReviewAll,
            minConfidence = options.AutoApplyMinConfidence,
            total = all.Count,
            shown,
            accuracy = new
            {
                reviewed = reviewed.Count,
                agreed = reviewed.Count(r => r.Agreed),
                byModel = reviewed.GroupBy(r => r.Model ?? "").Select(g => new { model = g.Key, reviewed = g.Count(), agreed = g.Count(r => r.Agreed) }),
            },
            facets,
            items,
        });
    }

    private static async Task<IResult> ApplyAsync(
        ReviewApplyInput input, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, TimeProvider clock, ILoggerFactory loggers,
        CancellationToken ct)
    {
        var decisions = input.Items ?? [];
        if (decisions.Length is 0 or > MaxBatch) return Bad($"Chọn từ 1 đến {MaxBatch} thư.");
        if (decisions.Any(d => !Categories.IsKnown(d.Category))) return Bad("Có nhóm không hợp lệ.");
        if (decisions.DistinctBy(d => d.JobId).Count() != decisions.Length) return Bad("Một thư được chọn hai lần.");

        var ids = decisions.Select(d => d.JobId).ToList();
        Dictionary<long, string> accountOf;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            accountOf = await db.AiJobs.Where(j => EF.Parameter(ids).Contains(j.Id))
                .Join(db.Messages, j => j.MessageId, m => m.Id, (j, m) => new { j.Id, m.AccountId }).ToDictionaryAsync(p => p.Id, p => p.AccountId, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var log = loggers.CreateLogger(typeof(AiApply));
        var gone = decisions.Count(d => !accountOf.ContainsKey(d.JobId));
        var byAccount = decisions.Where(d => accountOf.ContainsKey(d.JobId)).GroupBy(d => accountOf[d.JobId]).ToDictionary(g => g.Key, g => g.ToArray());
        var (applied, skipped, failed) = await PerAccount.ApplyAsync(byAccount.Keys, accountId =>
            AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (db, _, gmail) =>
            {
                var mailbox = quotas.Mailbox(gmail, accountId);
                var removed = new HashSet<string>();
                var outcome = await AiApply.ReviewAsync(db, accountId, mailbox, byAccount[accountId], now, log, ct, removed);
                await LabelPrune.AfterAsync(mailbox, removed, log, ct);
                return Results.Ok(outcome);
            }), log, ct);
        return Results.Ok(new { applied, skipped = skipped + gone, failed });
    }

    private static async Task<IResult> SkipAsync(ReviewSkipInput input, IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock, CancellationToken ct)
    {
        var ids = input.JobIds ?? [];
        if (ids.Length is 0 or > MaxBatch) return Bad($"Chọn từ 1 đến {MaxBatch} thư.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return Results.Ok(new { skipped = await AiApply.SkipAsync(db, [.. ids.Distinct()], clock.GetUtcNow().UtcDateTime, ct) });
    }

    // D15: auto-label on lets the sync rounds label what the AI is sure of; off sends every new answer to review again.
    private static async Task<IResult> SetAutoAsync(AutoInput input, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        if (input.Enabled is not { } enabled) return Bad("Thiếu enabled.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var state = await db.AiStates.SingleAsync(s => s.Id == AiState.SingleId, ct);
        state.ReviewAll = !enabled;
        await db.SaveChangesAsync(ct);
        if (!enabled)
            await db.AiJobs.Where(j => j.State == AiJobState.Ready).ExecuteUpdateAsync(s => s.SetProperty(j => j.State, AiJobState.NeedsReview), ct);
        return Results.NoContent();
    }

    private static IResult Bad(string detail) => Results.Problem(detail, statusCode: StatusCodes.Status400BadRequest);

    private static IResult Conflict(string detail) => Results.Problem(detail, statusCode: StatusCodes.Status409Conflict);
}
