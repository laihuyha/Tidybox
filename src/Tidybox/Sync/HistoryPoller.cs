using System.Diagnostics;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Data;
using Tidybox.Logging;
using Tidybox.Rules;

namespace Tidybox.Sync;

public sealed class HistoryPoller(
    IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, SyncHealth health, IConfiguration config, TimeProvider clock,
    ILogger<HistoryPoller> log)
    : BackgroundService
{
    private readonly TimeSpan _interval = TimeSpan.FromSeconds(Math.Max(5, config.GetValue("Tidybox:PollSeconds", 15)));
    private readonly HashSet<string> _labelChecked = [];
    private readonly IdleTally _idle = new(TimeSpan.FromHours(1));
    private bool? _claudeLoginWasEnabled;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval, clock);
        do
        {
            try
            {
                await PollAllAsync(stoppingToken);
            }
            // A Google.Apis HTTP timeout is a TaskCanceledException too; only shutdown may end the loop.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(ex, "Sync round failed; retrying next round");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PollAllAsync(CancellationToken ct)
    {
        var claudeLogin = ClaudeLoginOptions.FromConfig(config);
        LogWhenClaudeLoginToggles(claudeLogin);

        var flow = auth.TryGetFlow();
        if (flow is null) return;

        List<string> accountIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            accountIds = await db.Accounts.Where(a => a.Status == AccountStatus.Connected).Select(a => a.Id).ToListAsync(ct);
        // An account that dropped out (needs reconnecting, by the poller or a button) gets its label re-checked when back.
        _labelChecked.IntersectWith(accountIds);

        using var scope = RunScope.Begin(log, "sync");
        var changes = 0;
        foreach (var accountId in accountIds.Where(health.ShouldTry))
        {
            try
            {
                using var accountLock = await auth.Locks.AcquireAsync(accountId, ct);
                var started = Stopwatch.GetTimestamp();
                var summary = await SyncAccountAsync(flow, accountId, claudeLogin, ct);
                health.Succeeded(accountId);
                changes += summary.Changes;
                if (summary.Changes > 0)
                    log.LogInformation("Sync {AccountId}: {Changes} change(s), {Fetched} new, {Deleted} deleted, {Edited} label edit(s) in {ElapsedMs} ms",
                        accountId, summary.Changes, summary.Fetched, summary.Deleted, summary.Edited, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var problem = health.Failed(accountId, ex);
                log.LogWarning(ex, "Sync failed {Failures} time(s) in a row for account {AccountId}; next try at {RetryAt}",
                    problem.Failures, accountId, problem.RetryAtUtc);
            }
        }
        if (changes == 0 && _idle.Add(clock.GetUtcNow()) is { } idle)
            log.LogInformation("Sync idle: {Rounds} round(s) without changes since {Since}", idle.Rounds, idle.Since);
    }

    private void LogWhenClaudeLoginToggles(ClaudeLoginOptions options)
    {
        if (_claudeLoginWasEnabled == options.Enabled) return;
        _claudeLoginWasEnabled = options.Enabled;
        if (options.Enabled)
            log.LogInformation("Claude-Login rule is on for {Domain}, label {Label}", options.FromDomain, options.LabelName);
        else
            log.LogWarning("Claude-Login rule is off until PriorityRules:ClaudeLogin:FromDomain is set from a real message");
    }

    private async Task<SyncSummary> SyncAccountAsync(IAuthorizationCodeFlow flow, string accountId, ClaudeLoginOptions claudeLogin, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var account = await db.Accounts.FindAsync([accountId], ct);
        if (account is null) return SyncSummary.None;

        var token = await flow.LoadTokenAsync(accountId, ct);
        if (token is null)
        {
            await MarkNeedsReauthAsync(db, account, ct);
            return SyncSummary.None;
        }

        using var gmail = GmailAuth.CreateGmail(flow, accountId, token);
        try
        {
            var recheckLabel = !_labelChecked.Contains(accountId);
            var summary = await AccountSync.RunAsync(db, account, quotas.Mailbox(gmail, accountId), claudeLogin, RuleOptions.FromConfig(config), recheckLabel, clock, log, ct);
            _labelChecked.Add(accountId);
            return summary;
        }
        catch (TokenResponseException ex) when (GmailAuth.NeedsReauth(ex))
        {
            await MarkNeedsReauthAsync(db, account, ct);
            return SyncSummary.None;
        }
    }

    private async Task MarkNeedsReauthAsync(TidyboxDb db, Account account, CancellationToken ct)
    {
        account.Status = AccountStatus.NeedsReauth;
        await db.SaveChangesAsync(ct);
        log.LogWarning("Account {AccountId} needs to reconnect", account.Id);
    }
}
