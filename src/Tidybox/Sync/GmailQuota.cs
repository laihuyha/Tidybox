using System.Collections.Concurrent;
using System.Net;
using System.Threading.RateLimiting;
using Google;

namespace Tidybox.Sync;

public sealed class GmailQuota(TimeSpan firstRetryDelay)
{
    private const int MaxRetries = 5;

    // A 600-unit burst plus 70 units a second keeps any 60-second window at or under 4,800 units, 80% of Gmail's 6,000 per user.
    private readonly TokenBucketRateLimiter _bucket = new(new TokenBucketRateLimiterOptions
    {
        TokenLimit = 600,
        TokensPerPeriod = 70,
        ReplenishmentPeriod = TimeSpan.FromSeconds(1),
        QueueLimit = int.MaxValue,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    public async Task<T> RunAsync<T>(int units, Func<Task<T>> call, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using (var lease = await _bucket.AcquireAsync(units, ct))
            {
                if (!lease.IsAcquired) throw new InvalidOperationException("Gmail quota queue rejected the request.");
            }

            try
            {
                return await call();
            }
            catch (GoogleApiException ex) when (attempt < MaxRetries && IsRateLimited(ex))
            {
                var delay = firstRetryDelay * (1 << attempt);
                await Task.Delay(delay * (0.5 + Random.Shared.NextDouble() / 2), ct);
            }
        }
    }

    public static bool IsRateLimited(GoogleApiException ex) =>
        ex.HttpStatusCode == HttpStatusCode.TooManyRequests
        || ex.HttpStatusCode == HttpStatusCode.Forbidden
            && (ex.Error?.Errors ?? []).Any(e => e.Reason is "rateLimitExceeded" or "userRateLimitExceeded");
}

public sealed class GmailQuotas(ILoggerFactory loggers)
{
    private readonly ConcurrentDictionary<string, GmailQuota> _byAccount = new();
    private readonly ILogger _mailboxLog = loggers.CreateLogger<LoggingMailbox>();

    public GmailQuota For(string accountId) => _byAccount.GetOrAdd(accountId, _ => new GmailQuota(TimeSpan.FromSeconds(1)));

    public IMailbox Mailbox(Google.Apis.Gmail.v1.GmailService gmail, string accountId) =>
        new LoggingMailbox(new GmailMailbox(gmail, For(accountId)), accountId, _mailboxLog);
}
