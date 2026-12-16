using System.Net;
using Google;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Util;
using HistoryType = Google.Apis.Gmail.v1.UsersResource.HistoryResource.ListRequest.HistoryTypesEnum;

namespace Tidybox.Sync;

public sealed class GmailMailbox(GmailService gmail, GmailQuota quota) : IMailbox
{
    // Gmail quota units per call (developers.google.com/workspace/gmail/api/reference/quota, checked 2026-12-09).
    private const int ProfileUnits = 1, LabelUnits = 1, CreateLabelUnits = 5, DeleteLabelUnits = 5, HistoryUnits = 2,
        ListMessagesUnits = 5, GetMessageUnits = 20, ModifyUnits = 5, BatchModifyUnits = 50;

    private static readonly string[] MetadataHeaders = ["From", "Subject", "Authentication-Results", "List-Id", "List-Unsubscribe"];
    private static readonly HistoryType[] HistoryTypes = [HistoryType.MessageAdded, HistoryType.LabelAdded, HistoryType.LabelRemoved, HistoryType.MessageDeleted];

    public async Task<ulong> GetCurrentHistoryIdAsync(CancellationToken ct) =>
        (await quota.RunAsync(ProfileUnits, () => gmail.Users.GetProfile("me").ExecuteAsync(ct), ct)).HistoryId
        ?? throw new InvalidOperationException("Gmail profile has no historyId.");

    public async Task<int?> GetInboxUnreadAsync(CancellationToken ct) =>
        (await quota.RunAsync(LabelUnits, () => gmail.Users.Labels.Get("me", "INBOX").ExecuteAsync(ct), ct)).ThreadsUnread;

    public async Task<HistoryPage> ListHistorySinceAsync(ulong startHistoryId, CancellationToken ct)
    {
        var changes = new List<HistoryChange>();
        ulong? latest = null;
        string? pageToken = null;
        do
        {
            var request = gmail.Users.History.List("me");
            request.StartHistoryId = startHistoryId;
            request.HistoryTypesList = new Repeatable<HistoryType>(HistoryTypes);
            request.MaxResults = 500;
            request.PageToken = pageToken;

            ListHistoryResponse page;
            try
            {
                page = await quota.RunAsync(HistoryUnits, () => request.ExecuteAsync(ct), ct);
            }
            catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
            {
                throw new HistoryExpiredException();
            }

            foreach (var record in page.History ?? [])
                changes.AddRange(ChangesIn(record));
            // Later pages report the mailbox as of their own request, which can include history we never listed.
            // Resuming from the first page re-reads a little at worst, and re-reading is harmless.
            latest ??= page.HistoryId;
            pageToken = page.NextPageToken;
        }
        while (pageToken is not null);

        return new HistoryPage(changes, latest ?? startHistoryId);
    }

    public async Task<MessageMeta?> GetMetadataAsync(string messageId, CancellationToken ct)
    {
        var request = gmail.Users.Messages.Get("me", messageId);
        request.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
        request.MetadataHeaders = new Repeatable<string>(MetadataHeaders);
        request.Fields = "threadId,labelIds,internalDate,snippet,payload/headers";
        try
        {
            var message = await quota.RunAsync(GetMessageUnits, () => request.ExecuteAsync(ct), ct);
            return new MessageMeta(
                [.. message.LabelIds ?? []],
                [.. (message.Payload?.Headers ?? []).Select(h => new MessageHeader(h.Name, h.Value))],
                message.ThreadId,
                message.InternalDate is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null,
                message.Snippet);
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task ModifyLabelsAsync(string messageId, string? addLabelId, string? removeLabelId, CancellationToken ct) =>
        quota.RunAsync(ModifyUnits, () => gmail.Users.Messages.Modify(new ModifyMessageRequest
        {
            AddLabelIds = addLabelId is null ? null : [addLabelId],
            RemoveLabelIds = removeLabelId is null ? null : [removeLabelId],
        }, "me", messageId).ExecuteAsync(ct), ct);

    public async Task<string> EnsureLabelAsync(string name, CancellationToken ct)
    {
        var existing = (await quota.RunAsync(LabelUnits, () => gmail.Users.Labels.List("me").ExecuteAsync(ct), ct)).Labels ?? [];
        var id = "";
        var path = "";
        foreach (var segment in name.Split('/'))
        {
            path = path.Length == 0 ? segment : $"{path}/{segment}";
            // Gmail label names are unique ignoring case; creating "Hub" next to "hub" fails with 409.
            // Normalized too: "Hoá đơn" can arrive composed or decomposed.
            var match = existing.FirstOrDefault(l =>
                string.Equals(l.Name?.Normalize(), path.Normalize(), StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                id = await CreateLabelAsync(path, ct);
                continue;
            }
            id = match.Id;
            path = match.Name;
        }
        return id;
    }

    public async Task<IReadOnlyDictionary<string, string>> ListLabelsAsync(CancellationToken ct) =>
        ((await quota.RunAsync(LabelUnits, () => gmail.Users.Labels.List("me").ExecuteAsync(ct), ct)).Labels ?? [])
        .ToDictionary(l => l.Id, l => l.Name);

    public async Task<int?> CountMessagesAsync(string labelId, CancellationToken ct) =>
        (await quota.RunAsync(LabelUnits, () => gmail.Users.Labels.Get("me", labelId).ExecuteAsync(ct), ct)).MessagesTotal;

    public Task DeleteLabelAsync(string labelId, CancellationToken ct) =>
        quota.RunAsync(DeleteLabelUnits, () => gmail.Users.Labels.Delete("me", labelId).ExecuteAsync(ct), ct);

    public Task BatchModifyAsync(
        IReadOnlyList<string> messageIds, IReadOnlyList<string> addLabelIds, IReadOnlyList<string> removeLabelIds, CancellationToken ct) =>
        quota.RunAsync(BatchModifyUnits, () => gmail.Users.Messages.BatchModify(new BatchModifyMessagesRequest
        {
            Ids = [.. messageIds],
            AddLabelIds = addLabelIds.Count == 0 ? null : [.. addLabelIds],
            RemoveLabelIds = removeLabelIds.Count == 0 ? null : [.. removeLabelIds],
        }, "me").ExecuteAsync(ct), ct);

    public async Task<MessageIdPage> ListMessageIdsAsync(string query, string? pageToken, CancellationToken ct)
    {
        var request = gmail.Users.Messages.List("me");
        request.Q = query;
        request.MaxResults = 500;
        request.PageToken = pageToken;
        request.Fields = "messages/id,nextPageToken";
        // With `fields` set, a search that finds nothing comes back as an empty body, so the page itself is null.
        var page = await quota.RunAsync(ListMessagesUnits, () => request.ExecuteAsync(ct), ct);
        return new MessageIdPage([.. (page?.Messages ?? []).Select(m => m.Id)], page?.NextPageToken);
    }

    public async Task<string?> FindLatestAsync(string query, CancellationToken ct)
    {
        var request = gmail.Users.Messages.List("me");
        request.Q = query;
        request.MaxResults = 1;
        return (await quota.RunAsync(ListMessagesUnits, () => request.ExecuteAsync(ct), ct)).Messages?.FirstOrDefault()?.Id;
    }

    private static IEnumerable<HistoryChange> ChangesIn(History record) =>
        (record.MessagesAdded ?? []).Select(a => new HistoryChange(HistoryKind.Added, a.Message.Id, [.. a.Message.LabelIds ?? []]))
        .Concat((record.LabelsAdded ?? []).Select(l => new HistoryChange(HistoryKind.LabelsAdded, l.Message.Id, [.. l.LabelIds ?? []])))
        .Concat((record.LabelsRemoved ?? []).Select(l => new HistoryChange(HistoryKind.LabelsRemoved, l.Message.Id, [.. l.LabelIds ?? []])))
        .Concat((record.MessagesDeleted ?? []).Select(d => new HistoryChange(HistoryKind.Deleted, d.Message.Id, [])));

    private async Task<string> CreateLabelAsync(string name, CancellationToken ct) =>
        (await quota.RunAsync(CreateLabelUnits, () => gmail.Users.Labels.Create(
            new Label { Name = name, LabelListVisibility = "labelShow", MessageListVisibility = "show" }, "me").ExecuteAsync(ct), ct)).Id;
}
