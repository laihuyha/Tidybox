using Tidybox.Data;

namespace Tidybox.Ai;

public sealed record AiCandidate(long JobId, AiPriority Priority, DateTime EnqueuedAtUtc, int Attempts, DateTime? NextAttemptAtUtc);

public static class AiBatchPicker
{
    // One batch of queued jobs, or none yet. New mail goes first and waits up to MaxWait for company;
    // resort mail runs while new mail is still gathering company, as long as the day has room past the share kept for new mail.
    public static IReadOnlyList<long> Pick(IReadOnlyList<AiCandidate> queued, int callsToday, AiOptions options, DateTime now)
    {
        if (callsToday >= options.DailyCalls) return [];
        var due = queued.Where(c => c.NextAttemptAtUtc is null || c.NextAttemptAtUtc <= now).ToList();

        var fresh = Oldest(due, AiPriority.New);
        if (fresh.Count > 0)
        {
            var size = SizeFor(fresh[0], options);
            var ready = fresh.Count >= size || fresh[0].Attempts > 0 || now - fresh[0].EnqueuedAtUtc >= options.MaxWait;
            if (ready) return Ids(fresh, size);
        }
        if (callsToday >= options.DailyCalls * AiOptions.BackfillShare) return [];

        var backfill = Oldest(due, AiPriority.Backfill);
        return backfill.Count == 0 ? [] : Ids(backfill, SizeFor(backfill[0], options));
    }

    // A batch that failed comes back half as big each time, until the message that breaks it is alone.
    public static int SizeFor(AiCandidate oldest, AiOptions options) => Math.Max(1, options.BatchSize >> Math.Min(oldest.Attempts, 16));

    private static List<AiCandidate> Oldest(IEnumerable<AiCandidate> due, AiPriority priority) =>
        [.. due.Where(c => c.Priority == priority).OrderBy(c => c.EnqueuedAtUtc).ThenBy(c => c.JobId)];

    private static long[] Ids(IEnumerable<AiCandidate> candidates, int size) => [.. candidates.Take(size).Select(c => c.JobId)];
}
