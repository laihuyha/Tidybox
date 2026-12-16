using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Logging;
using Tidybox.Rules;

namespace Tidybox.Ai;

// Claims batches one by one and runs up to Ai:Concurrency claude calls side by side; the sync rounds label what it decides.
public sealed class AiWorker(
    IDbContextFactory<TidyboxDb> dbFactory, IClaudeRunner claude, AiActivity activity, IConfiguration config, TimeProvider clock,
    ILogger<AiWorker> log)
    : BackgroundService
{
    private const string FailedOutsideClaude = "Tidybox lỗi khi ghi kết quả AI, tự thử lại sau.";
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(10), AfterFailure = TimeSpan.FromMinutes(1);
    private readonly List<Task> _running = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A batch cut off by the last shutdown goes again; a second opinion cut off goes back to review.
        await using (var db = await dbFactory.CreateDbContextAsync(stoppingToken))
            await AiRunner.ReleaseAfterRestartAsync(db, stoppingToken);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                _running.RemoveAll(t => t.IsCompleted);
                var options = AiOptions.FromConfig(config);
                var wait = _running.Count >= options.Concurrency ? Idle : await ClaimAsync(options, stoppingToken);
                if (wait == TimeSpan.Zero) continue;
                await Task.WhenAny([.. _running, Task.Delay(wait, clock, stoppingToken)]);
            }
        }
        finally
        {
            await Task.WhenAll(_running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task<TimeSpan> ClaimAsync(AiOptions options, CancellationToken ct)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var (worked, batch) = await AiRunner.ClaimAsync(db, claude, options, activity, _running.Count, clock, log, ct);
            if (batch is not null) _running.Add(ClassifyAsync(batch, options, ct));
            return worked ? TimeSpan.Zero : Idle;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "AI round failed; retrying in {Delay}", AfterFailure);
            return AfterFailure;
        }
    }

    private async Task ClassifyAsync(AiBatch batch, AiOptions options, CancellationToken ct)
    {
        await Task.Yield();
        using var scope = RunScope.Begin(log, "ai");
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await AiRunner.ClassifyAsync(db, claude, options, RuleOptions.FromConfig(config).PaymentKeywords, batch, activity, clock, log, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "AI batch of {Count} failed outside claude; counting an attempt and putting it back in the queue", batch.JobIds.Count);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
                await AiRunner.RequeueAfterFailureAsync(db, batch.JobIds, FailedOutsideClaude, clock.GetUtcNow().UtcDateTime, CancellationToken.None);
            }
            catch (Exception requeue)
            {
                log.LogError(requeue, "AI batch of {Count} stays Running until the next start: could not put it back", batch.JobIds.Count);
            }
        }
    }
}
