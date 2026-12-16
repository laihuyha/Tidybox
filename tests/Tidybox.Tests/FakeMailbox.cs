using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Tests;

internal static class TestMail
{
    internal static readonly IEqualityComparer<(string[], string[], string[])> TupleOfArrays =
        EqualityComparer<(string[], string[], string[])>.Create(
            (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3),
            t => t.Item1.Length);

    internal static MessageHeader[] Headers(string from, string subject = "Hello", string? dmarcPassFor = null)
    {
        List<MessageHeader> headers = [new("From", from), new("Subject", subject)];
        if (dmarcPassFor is not null)
            headers.Add(new("Authentication-Results", $"mx.google.com; dmarc=pass (p=REJECT) header.from={dmarcPassFor}"));
        return [.. headers];
    }
}

// History is never consumed, so every round sees all of it again, as after a crash before historyId was saved.
internal sealed class FakeMailbox : IMailbox
{
    public const string LabelId = "Label_7";
    public const ulong CurrentHistoryId = 900;
    public static readonly DateTime ReceivedAt = new(2026, 12, 8, 7, 30, 0, DateTimeKind.Utc);

    private readonly Dictionary<string, MessageMeta> _messages = [];
    private readonly List<HistoryChange> _history = [];

    public bool HistoryExpired { get; set; }
    public string? FailOnMessage { get; set; }
    public Exception Failure { get; set; } = new HttpRequestException("network down");
    public string? FailModifyOn { get; set; }
    public Exception ModifyFailure { get; set; } = new HttpRequestException("connection reset");
    public int EnsureLabelCalls { get; private set; }
    public string? LastEnsuredName { get; private set; }
    public int MetadataCalls { get; private set; }
    public List<(string Id, string? Add, string? Remove)> Modifications { get; } = [];

    public void Added(string id, MessageHeader[] headers, params string[] labelIds) => Add(id, headers, ["INBOX", .. labelIds]);

    public void Sent(string id, MessageHeader[] headers, params string[] labelIds) => Add(id, headers, ["SENT", .. labelIds]);

    public void Draft(string id) => Add(id, [], ["DRAFT"]);

    public void Deleted(string id) => _history.Add(new HistoryChange(HistoryKind.Deleted, id, []));

    public void LabelsChanged(string id, string[] added, string[] removed)
    {
        _history.Add(new HistoryChange(HistoryKind.LabelsAdded, id, added));
        _history.Add(new HistoryChange(HistoryKind.LabelsRemoved, id, removed));
    }

    private void Add(string id, MessageHeader[] headers, string[] labelIds)
    {
        _history.Add(new HistoryChange(HistoryKind.Added, id, labelIds));
        _messages[id] = new MessageMeta(labelIds, headers, $"t-{id}", ReceivedAt);
        _listed.Add(id);
    }

    // Mail from before the account was connected: listed by search, never seen in history.
    public void Old(string id, MessageHeader[] headers, DateTime receivedAt, params string[] labelIds)
    {
        _messages[id] = new MessageMeta(["INBOX", .. labelIds], headers, $"t-{id}", receivedAt);
        _listed.Add(id);
    }

    private readonly List<string> _listed = [];
    public List<string> Queries { get; } = [];
    public int PageSize { get; set; } = 500;
    public string? FailListAt { get; set; }
    public Action<string?>? BeforeList { get; set; }

    // Every message in the order added, a page at a time; the query is recorded, not applied.
    public Task<MessageIdPage> ListMessageIdsAsync(string query, string? pageToken, CancellationToken ct)
    {
        Queries.Add(query);
        BeforeList?.Invoke(pageToken);
        if (pageToken is not null && pageToken == FailListAt)
        {
            FailListAt = null;
            throw new HttpRequestException("network down");
        }
        var start = pageToken is null ? 0 : int.Parse(pageToken);
        var next = start + PageSize < _listed.Count ? (start + PageSize).ToString() : null;
        return Task.FromResult(new MessageIdPage([.. _listed.Skip(start).Take(PageSize)], next));
    }

    public int? InboxUnread { get; set; }

    public Task<ulong> GetCurrentHistoryIdAsync(CancellationToken ct) => Task.FromResult(CurrentHistoryId);

    public Exception? InboxUnreadFailure { get; set; }

    public Task<int?> GetInboxUnreadAsync(CancellationToken ct) =>
        InboxUnreadFailure is { } failure ? Task.FromException<int?>(failure) : Task.FromResult(InboxUnread);

    public Task<HistoryPage> ListHistorySinceAsync(ulong startHistoryId, CancellationToken ct) =>
        HistoryExpired ? throw new HistoryExpiredException() : Task.FromResult(new HistoryPage([.. _history], 150));

    public Action<string>? BeforeMetadata { get; set; }

    public Task<MessageMeta?> GetMetadataAsync(string messageId, CancellationToken ct)
    {
        MetadataCalls++;
        BeforeMetadata?.Invoke(messageId);
        if (messageId == FailOnMessage) throw Failure;
        return Task.FromResult(_messages.GetValueOrDefault(messageId));
    }

    public Task ModifyLabelsAsync(string messageId, string? addLabelId, string? removeLabelId, CancellationToken ct)
    {
        if (messageId == FailModifyOn) throw ModifyFailure;
        Modifications.Add((messageId, addLabelId, removeLabelId));
        var message = _messages[messageId];
        var labels = message.LabelIds.Where(l => l != removeLabelId).Concat(addLabelId is null ? [] : [addLabelId]);
        _messages[messageId] = message with { LabelIds = [.. labels.Distinct()] };
        return Task.CompletedTask;
    }

    // Category labels get their own ids; anything else (the Claude-Login label) is LabelId, as before.
    public Task<string> EnsureLabelAsync(string name, CancellationToken ct)
    {
        EnsureLabelCalls++;
        LastEnsuredName = name;
        return Task.FromResult(Categories.Of(name) is null ? LabelId : UserLabel(name));
    }

    public string UserLabel(string name)
    {
        if (!_labels.TryGetValue(name, out var id)) _labels[name] = id = $"Label_{100 + _labelsCreated++}";
        return id;
    }

    public Task<IReadOnlyDictionary<string, string>> ListLabelsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(_labels.ToDictionary(p => p.Value, p => p.Key));

    public Task<int?> CountMessagesAsync(string labelId, CancellationToken ct) =>
        Task.FromResult<int?>(_messages.Values.Count(m => m.LabelIds.Contains(labelId)));

    public List<string> DeletedLabels { get; } = [];

    public Task DeleteLabelAsync(string labelId, CancellationToken ct)
    {
        DeletedLabels.Add(labelId);
        _labels.Remove(_labels.Single(p => p.Value == labelId).Key);
        return Task.CompletedTask;
    }

    // Echoes each change into history, as Gmail does, so the next round sees the tool's own labels come back.
    public string? FailBatchOn { get; set; }
    public Exception BatchFailure { get; set; } = new HttpRequestException("timed out");
    public bool BatchFailsAfterLanding { get; set; }

    public Task BatchModifyAsync(IReadOnlyList<string> messageIds, IReadOnlyList<string> addLabelIds, IReadOnlyList<string> removeLabelIds, CancellationToken ct)
    {
        var fails = FailBatchOn is not null && messageIds.Contains(FailBatchOn);
        if (fails && !BatchFailsAfterLanding) throw BatchFailure;
        BatchModifications.Add(([.. messageIds], [.. addLabelIds], [.. removeLabelIds]));
        foreach (var id in messageIds)
        {
            var message = _messages[id];
            _messages[id] = message with { LabelIds = [.. message.LabelIds.Except(removeLabelIds).Concat(addLabelIds).Distinct()] };
            LabelsChanged(id, [.. addLabelIds], [.. removeLabelIds]);
        }
        return fails ? throw BatchFailure : Task.CompletedTask;
    }

    public List<(string[] Ids, string[] Add, string[] Remove)> BatchModifications { get; } = [];
    private readonly Dictionary<string, string> _labels = [];
    private int _labelsCreated;
}
