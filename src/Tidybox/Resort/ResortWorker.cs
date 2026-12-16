using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Google;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Data;
using Tidybox.Logging;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Resort;

// One job per account at a time, oldest first; accounts run side by side, each on its own Gmail quota.
// A job left Running by a restart carries on from its saved page.
public sealed class ResortWorker(
    IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, IConfiguration config, TimeProvider clock,
    ILogger<ResortWorker> log)
    : BackgroundService
{
    private const string NeedsReauth = "Tài khoản cần kết nối lại. Kết nối lại rồi chạy lượt mới.";
    private const string Retrying = "Gmail lỗi hoặc mất mạng, Tidybox tự thử lại sau 30 giây.";
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(2), AfterFailure = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, Task> _running = [];
    private readonly ConcurrentDictionary<string, DateTimeOffset> _retryAt = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var accountId in _running.Where(r => r.Value.IsCompleted).Select(r => r.Key).ToList())
                    _running.Remove(accountId);
                try
                {
                    await StartWaitingJobsAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Could not start resort jobs; trying again shortly");
                }
                await Task.Delay(Idle, clock, stoppingToken);
            }
        }
        finally
        {
            await Task.WhenAll(_running.Values).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task StartWaitingJobsAsync(CancellationToken ct)
    {
        var flow = auth.TryGetFlow();
        if (flow is null) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var jobs = await db.ResortJobs.AsNoTracking()
            .Where(j => j.State == ResortState.Queued || j.State == ResortState.Running)
            .OrderBy(j => j.Id).Select(j => new { j.Id, j.AccountId }).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var job in jobs.DistinctBy(j => j.AccountId))
        {
            if (_running.ContainsKey(job.AccountId) || _retryAt.GetValueOrDefault(job.AccountId) > now) continue;
            _running[job.AccountId] = RunJobAsync(flow, job.Id, job.AccountId, ct);
        }
    }

    private async Task RunJobAsync(IAuthorizationCodeFlow flow, int jobId, string accountId, CancellationToken ct)
    {
        await Task.Yield();
        using var scope = RunScope.Begin(log, "resort");
        try
        {
            await RunAsync(flow, jobId, ct);
        }
        // A Google.Apis HTTP timeout is a TaskCanceledException too; only shutdown may end the job.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Resort job {JobId} failed; retrying in {Delay}", jobId, AfterFailure);
            _retryAt[accountId] = clock.GetUtcNow() + AfterFailure;
        }
    }

    private async Task RunAsync(IAuthorizationCodeFlow flow, int jobId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var job = await db.ResortJobs.FindAsync([jobId], ct);
        if (job is not { State: ResortState.Queued or ResortState.Running }) return;

        var account = await db.Accounts.FindAsync([job.AccountId], ct);
        var token = account?.Status == AccountStatus.Connected ? await flow.LoadTokenAsync(job.AccountId, ct) : null;
        if (token is null)
        {
            await FailAsync(db, job.Id, NeedsReauth, ct);
            return;
        }

        using var gmail = GmailAuth.CreateGmail(flow, job.AccountId, token);
        try
        {
            log.LogInformation("Resort job {JobId} for {AccountId} started at {Scanned} scanned", job.Id, job.AccountId, job.Scanned);
            var started = Stopwatch.GetTimestamp();
            await Resorter.RunAsync(db, job, quotas.Mailbox(gmail, job.AccountId), RuleOptions.FromConfig(config), clock, log, ct);
            log.LogInformation("Resort job {JobId} ended {State}: {Scanned} scanned in {ElapsedMs} ms",
                job.Id, job.State, job.Scanned, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (TokenResponseException ex) when (GmailAuth.NeedsReauth(ex))
        {
            await FailAsync(db, job.Id, NeedsReauth, ct);
        }
        // Rate limits (429, or 403 rateLimitExceeded) past GmailQuota's own retries wait like any other passing error;
        // any other 4xx will not pass on a retry and would hold the account's jobs up.
        catch (GoogleApiException ex) when ((int)ex.HttpStatusCode is >= 400 and < 500 && !GmailQuota.IsRateLimited(ex))
        {
            await FailAsync(db, job.Id, $"Gmail từ chối ({(int)ex.HttpStatusCode} {ex.Error?.Errors?.FirstOrDefault()?.Reason}). Chạy lượt mới để thử lại.", ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Stays Running: the next try resumes from the saved page. Written past the change tracker, which may hold the failed insert.
            await db.ResortJobs.Where(j => j.Id == job.Id && j.State == ResortState.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Error, Retrying), CancellationToken.None);
            throw;
        }
    }

    private async Task FailAsync(TidyboxDb db, int jobId, string error, CancellationToken ct) =>
        await db.ResortJobs.Where(j => j.Id == jobId && (j.State == ResortState.Queued || j.State == ResortState.Running)).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.State, ResortState.Failed)
            .SetProperty(j => j.Error, error)
            .SetProperty(j => j.FinishedAtUtc, clock.GetUtcNow().UtcDateTime), ct);
}
