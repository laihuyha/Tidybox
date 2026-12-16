using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Resort;

public sealed record ResortInput(string? AccountId, DateTime? FromUtc, DateTime? ToUtc);

public sealed record ResortApplyInput(bool UseAi);

public static class ResortEndpoints
{
    private const int ListSize = 20;
    private static readonly ConcurrentDictionary<int, byte> Applying = new();

    public static void MapResortEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/resort").AddEndpointFilter<Tidybox.Logging.UserActionFilter>();
        api.MapGet("/", ListAsync);
        api.MapPost("/", StartAsync);
        api.MapPost("/{id:int}/cancel", CancelAsync);
        api.MapPost("/{id:int}/apply", ApplyAsync);
    }

    private static async Task<IResult> ListAsync(IDbContextFactory<TidyboxDb> dbFactory, IConfiguration config, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var jobs = await db.ResortJobs.AsNoTracking().OrderByDescending(j => j.Id).Take(ListSize).ToListAsync(ct);
        var rules = await db.Rules.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);
        var (ai, ruleOptions) = (AiOptions.FromConfig(config), RuleOptions.FromConfig(config));
        // Only a job still waiting for Áp dụng offers the AI, so the count runs for one or two jobs, not the whole list.
        var forAi = new Dictionary<int, int>();
        foreach (var job in jobs.Where(j => j.State == ResortState.Done && j.AppliedAtUtc is null))
            forAi[job.Id] = (await AiApply.BackfillCandidatesAsync(db, ai, ruleOptions, ScopeOf(job), ct, track: false)).Count;
        return Results.Ok(jobs.Select(j => ToView(j, rules, forAi.GetValueOrDefault(j.Id), ai.BatchSize)));
    }

    private static AiScope ScopeOf(ResortJob job) => new(job.AccountId, job.FromUtc, job.ToUtc);

    private static async Task<IResult> StartAsync(ResortInput input, IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var account = input.AccountId is null ? null : await db.Accounts.FindAsync([input.AccountId], ct);
        if (account is null) return BadRequest("Chọn một tài khoản.");
        if (account.Status != AccountStatus.Connected) return Conflict("Tài khoản cần kết nối lại trước.");
        if (input.ToUtc is not { } requestedTo) return BadRequest("Chọn ngày kết thúc.");

        var now = clock.GetUtcNow().UtcDateTime;
        // Mail newer than the last sync round belongs to the rules on new mail; stored here first, they would never see it.
        var lastSync = account.LastSyncAtUtc ?? now;
        var to = requestedTo.ToUniversalTime() < lastSync ? requestedTo.ToUniversalTime() : lastSync;
        var from = input.FromUtc?.ToUniversalTime();
        if (from >= requestedTo.ToUniversalTime()) return BadRequest("Ngày bắt đầu phải trước ngày kết thúc.");
        if (from >= to) return Conflict("Tài khoản chưa đồng bộ tới khoảng ngày này. Chờ vòng đồng bộ kế tiếp rồi thử lại.");
        if (await db.ResortJobs.AnyAsync(j => j.AccountId == account.Id && (j.State == ResortState.Queued || j.State == ResortState.Running), ct))
            return Conflict("Tài khoản này đang có một lượt sắp xếp lại chưa xong.");

        var job = new ResortJob { AccountId = account.Id, FromUtc = from, ToUtc = to, State = ResortState.Queued, CreatedAtUtc = now };
        db.ResortJobs.Add(job);
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToView(job, new Dictionary<int, Rule>(), 0, 1));
    }

    private static async Task<IResult> CancelAsync(int id, IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var cancelled = await db.ResortJobs.Where(j => j.Id == id && (j.State == ResortState.Queued || j.State == ResortState.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, ResortState.Cancelled).SetProperty(j => j.FinishedAtUtc, now), ct);
        return cancelled == 0 ? Conflict("Lượt này đã dừng.") : Results.NoContent();
    }

    private static async Task<IResult> ApplyAsync(
        int id, ResortApplyInput? input, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, IConfiguration config,
        TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        ResortJob? found;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            found = await db.ResortJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);
        if (found is null) return NotFound("Không còn lượt này.");
        if (found.State != ResortState.Done) return Conflict("Lượt này chưa quét xong.");
        if (found.AppliedAtUtc is not null) return Conflict("Lượt này đã áp rồi.");
        if (!Applying.TryAdd(id, 0)) return Conflict("Lượt này đang áp.");

        var now = clock.GetUtcNow().UtcDateTime;
        // Not the request's token: a closed page must not stop an apply halfway. The guard above keeps a second one out.
        var none = CancellationToken.None;
        try
        {
            return await AccountEndpoints.WithAccountAsync(found.AccountId, auth, dbFactory, none, async (db, _, gmail) =>
            {
                var job = await db.ResortJobs.FirstAsync(j => j.Id == id, none);
                var mailbox = quotas.Mailbox(gmail, job.AccountId);
                var ruleOptions = RuleOptions.FromConfig(config);
                var outcome = await Resorter.ApplyAsync(db, job, mailbox, ruleOptions, now, loggers.CreateLogger(typeof(Resorter)), none);
                // After the rules, so mail a rule just filed is no longer a candidate; the AI worker labels the rest later (D21).
                // The job is applied by now and cannot be applied again, so a failure here must not hide the rules' result.
                var (aiQueued, aiError) = (0, (string?)null);
                if (input?.UseAi == true)
                {
                    try
                    {
                        aiQueued = await AiApply.BackfillAsync(db, AiOptions.FromConfig(config), ruleOptions, now, none, ScopeOf(job));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        loggers.CreateLogger(typeof(Resorter)).LogWarning(ex, "Resort job {JobId}: could not queue mail for the AI", job.Id);
                        aiError = "Chưa đưa được thư vào hàng chờ AI. Bấm Gửi AI các thư cũ ở Tổng quan.";
                    }
                }
                return Results.Ok(new { outcome.Applied, outcome.Skipped, AiQueued = aiQueued, AiError = aiError });
            });
        }
        finally
        {
            Applying.TryRemove(id, out _);
        }
    }

    private static object ToView(ResortJob job, IReadOnlyDictionary<int, Rule> rules, int aiCandidates, int batchSize)
    {
        var matches = Resorter.MatchesOf(job).Select(m =>
        {
            var rule = rules.GetValueOrDefault(m.RuleId);
            return new { m.RuleId, RuleName = rule?.Name, rule?.Category, Count = m.MessageIds.Length };
        }).ToList();
        return new
        {
            job.Id, job.AccountId, job.FromUtc, job.ToUtc, job.State, job.Scanned, job.Imported, job.Error,
            job.CreatedAtUtc, job.FinishedAtUtc, job.AppliedAtUtc, Applying = Applying.ContainsKey(job.Id),
            Matches = matches, Total = matches.Sum(m => m.Count),
            // An upper bound: a kind that has settled is filed without a call.
            AiCandidates = aiCandidates, AiCalls = (aiCandidates + batchSize - 1) / batchSize,
        };
    }

    private static IResult BadRequest(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);

    private static IResult Conflict(string message) => Results.Problem(message, statusCode: StatusCodes.Status409Conflict);

    private static IResult NotFound(string message) => Results.Problem(message, statusCode: StatusCodes.Status404NotFound);
}
