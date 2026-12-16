using System.Diagnostics;
using Google;

namespace Tidybox.Sync;

// Every Gmail call: operation, account, how many messages, duration, and the HTTP status when it fails.
// Reads that succeed are Debug (a sync round reads one message at a time); changes to Gmail are Information.
// Never logs a label name or a search query: those can carry a service or sender name.
public sealed class LoggingMailbox(IMailbox inner, string accountId, ILogger log) : IMailbox
{
    public Task<ulong> GetCurrentHistoryIdAsync(CancellationToken ct) =>
        RunAsync("GetCurrentHistoryId", false, () => inner.GetCurrentHistoryIdAsync(ct), _ => null);

    public Task<int?> GetInboxUnreadAsync(CancellationToken ct) =>
        RunAsync("GetInboxUnread", false, () => inner.GetInboxUnreadAsync(ct), _ => null);

    public Task<HistoryPage> ListHistorySinceAsync(ulong startHistoryId, CancellationToken ct) =>
        RunAsync("ListHistory", false, () => inner.ListHistorySinceAsync(startHistoryId, ct), page => page.Changes.Count);

    public Task<MessageMeta?> GetMetadataAsync(string messageId, CancellationToken ct) =>
        RunAsync("GetMetadata", false, () => inner.GetMetadataAsync(messageId, ct), meta => meta is null ? 0 : 1);

    public Task ModifyLabelsAsync(string messageId, string? addLabelId, string? removeLabelId, CancellationToken ct) =>
        RunAsync("ModifyLabels", true, async () => { await inner.ModifyLabelsAsync(messageId, addLabelId, removeLabelId, ct); return 1; }, n => n);

    public Task<string> EnsureLabelAsync(string name, CancellationToken ct) =>
        RunAsync("EnsureLabel", false, () => inner.EnsureLabelAsync(name, ct), _ => null);

    public Task<IReadOnlyDictionary<string, string>> ListLabelsAsync(CancellationToken ct) =>
        RunAsync("ListLabels", false, () => inner.ListLabelsAsync(ct), labels => labels.Count);

    public Task<int?> CountMessagesAsync(string labelId, CancellationToken ct) =>
        RunAsync("CountMessages", false, () => inner.CountMessagesAsync(labelId, ct), _ => null);

    public Task DeleteLabelAsync(string labelId, CancellationToken ct) =>
        RunAsync("DeleteLabel", true, async () => { await inner.DeleteLabelAsync(labelId, ct); return 1; }, n => n);

    public Task BatchModifyAsync(IReadOnlyList<string> messageIds, IReadOnlyList<string> addLabelIds, IReadOnlyList<string> removeLabelIds, CancellationToken ct) =>
        RunAsync("BatchModify", true, async () => { await inner.BatchModifyAsync(messageIds, addLabelIds, removeLabelIds, ct); return messageIds.Count; }, n => n);

    public Task<MessageIdPage> ListMessageIdsAsync(string query, string? pageToken, CancellationToken ct) =>
        RunAsync("ListMessageIds", false, () => inner.ListMessageIdsAsync(query, pageToken, ct), page => page.Ids.Count);

    private async Task<T> RunAsync<T>(string operation, bool changesGmail, Func<Task<T>> call, Func<T, int?> countOf)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await call();
            log.Log(changesGmail ? LogLevel.Information : LogLevel.Debug,
                "Gmail {Operation} ok for {AccountId}: {Count} item(s) in {ElapsedMs} ms", operation, accountId, countOf(result), Elapsed(started));
            return result;
        }
        catch (Exception ex)
        {
            // The caller logs the exception itself; this line only places the failed call in the flow.
            log.LogInformation("Gmail {Operation} failed for {AccountId}: {Status} {Error} after {ElapsedMs} ms",
                operation, accountId, (ex as GoogleApiException)?.HttpStatusCode is { } status ? (int)status : null, ex.GetType().Name, Elapsed(started));
            throw;
        }
    }

    private static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
