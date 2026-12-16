using System.Collections.Concurrent;
using Google;

namespace Tidybox.Sync;

public sealed record SyncProblem(int Failures, string Reason, DateTimeOffset RetryAtUtc);

// Sync failures per account: the wait doubles from one round up to 10 minutes, and the reason is shown on the overview.
// ponytail: kept in memory; a restart tries every account at once, which is what a fresh start should do anyway.
public sealed class SyncHealth(TimeProvider clock)
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(15), LongestWait = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, SyncProblem> _byAccount = new();

    public bool ShouldTry(string accountId) =>
        !_byAccount.TryGetValue(accountId, out var problem) || clock.GetUtcNow() >= problem.RetryAtUtc;

    public SyncProblem Failed(string accountId, Exception ex) =>
        _byAccount.AddOrUpdate(accountId,
            _ => Next(1, ex),
            (_, previous) => Next(previous.Failures + 1, ex));

    public void Succeeded(string accountId) => _byAccount.TryRemove(accountId, out _);

    public SyncProblem? ProblemOf(string accountId) => _byAccount.GetValueOrDefault(accountId);

    public static TimeSpan WaitAfter(int failures) =>
        TimeSpan.FromTicks(Math.Min(LongestWait.Ticks, FirstWait.Ticks * (1L << Math.Min(failures - 1, 16))));

    public static string ReasonOf(Exception ex) => ex switch
    {
        GoogleApiException g => $"Gmail báo lỗi {(int)g.HttpStatusCode} {g.Error?.Errors?.FirstOrDefault()?.Reason}".TrimEnd(),
        HttpRequestException or TaskCanceledException => "Không gọi được Gmail (lỗi mạng hoặc quá thời gian chờ).",
        _ => "Tidybox gặp lỗi khi đồng bộ, xem log.",
    };

    private SyncProblem Next(int failures, Exception ex) => new(failures, ReasonOf(ex), clock.GetUtcNow() + WaitAfter(failures));
}
