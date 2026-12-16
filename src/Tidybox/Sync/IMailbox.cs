namespace Tidybox.Sync;

public sealed record MessageHeader(string Name, string Value);

public sealed record MessageMeta(
    IReadOnlyList<string> LabelIds, IReadOnlyList<MessageHeader> Headers, string? ThreadId, DateTime? InternalDateUtc, string? Snippet = null);

public enum HistoryKind { Added, LabelsAdded, LabelsRemoved, Deleted }

// LabelIds: the message's labels for Added, the labels that changed for LabelsAdded/LabelsRemoved, empty for Deleted.
public sealed record HistoryChange(HistoryKind Kind, string MessageId, IReadOnlyList<string> LabelIds);

public sealed record HistoryPage(IReadOnlyList<HistoryChange> Changes, ulong LatestHistoryId);

public sealed record MessageIdPage(IReadOnlyList<string> Ids, string? NextPageToken);

public sealed class HistoryExpiredException() : Exception("Gmail no longer keeps history from the stored historyId.");

public interface IMailbox
{
    Task<ulong> GetCurrentHistoryIdAsync(CancellationToken ct);
    Task<int?> GetInboxUnreadAsync(CancellationToken ct);
    Task<HistoryPage> ListHistorySinceAsync(ulong startHistoryId, CancellationToken ct);
    Task<MessageMeta?> GetMetadataAsync(string messageId, CancellationToken ct);
    Task ModifyLabelsAsync(string messageId, string? addLabelId, string? removeLabelId, CancellationToken ct);
    Task<string> EnsureLabelAsync(string name, CancellationToken ct);
    Task<IReadOnlyDictionary<string, string>> ListLabelsAsync(CancellationToken ct);
    Task<int?> CountMessagesAsync(string labelId, CancellationToken ct);
    Task DeleteLabelAsync(string labelId, CancellationToken ct);
    Task BatchModifyAsync(IReadOnlyList<string> messageIds, IReadOnlyList<string> addLabelIds, IReadOnlyList<string> removeLabelIds, CancellationToken ct);
    Task<MessageIdPage> ListMessageIdsAsync(string query, string? pageToken, CancellationToken ct);
}
