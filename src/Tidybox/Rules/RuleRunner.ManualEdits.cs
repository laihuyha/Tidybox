using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

public static partial class RuleRunner
{
    #region Thư người dùng tự chuyển nhóm

    public static async Task ApplyManualEditsAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyList<LabelEdit> edits, DateTime now, ILogger log, CancellationToken ct)
    {
        IReadOnlyDictionary<string, string>? names = null;
        if (edits.Any(e => e.Added.Concat(e.Removed).Any(IsUserLabel)))
        {
            names = await mailbox.ListLabelsAsync(ct);
            await RecordManualEditsAsync(db, edits, names, now, ct);
            await db.SaveChangesAsync(ct);
        }
        await RemoveOldHubLabelsAsync(db, accountId, mailbox, names, now, log, ct);
    }

    private static async Task RecordManualEditsAsync(
        TidyboxDb db, IReadOnlyList<LabelEdit> edits, IReadOnlyDictionary<string, string> names, DateTime now, CancellationToken ct)
    {
        string? HubName(string id) => names.GetValueOrDefault(id) is { } name && Categories.Of(name) is not null ? name : null;

        foreach (var edit in edits)
        {
            var addedHub = edit.Added.Select(HubName).OfType<string>().ToList();
            var removedHub = edit.Removed.Any(id => HubName(id) is not null);
            if (addedHub.Count == 0 && !removedHub) continue;

            var classification = await db.Classifications.FindAsync([edit.Message.Id], ct);
            // A Hub label equal to the stored one is the tool's own change coming back through history.
            var movedTo = addedHub.FirstOrDefault(name => !Categories.SameLabel(name, classification?.LabelPath));
            if (movedTo is not null)
            {
                classification = Track(db, classification, edit.Message.Id, now);
                (classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.CleanupPending) =
                    (Categories.Of(movedTo), movedTo, ClassificationSource.User, null, true);
            }
            else if (removedHub && !AccountSync.LabelsOf(edit.Message).Any(id => HubName(id) is not null) && classification is { Category: not null })
            {
                classification = Track(db, classification, edit.Message.Id, now);
                (classification.Category, classification.LabelPath, classification.Source, classification.RuleId) =
                    (null, null, ClassificationSource.User, null);
            }
        }
    }

    // Driven by CleanupPending rather than by the edit itself, so a removal that times out is retried next round
    // even though the history that showed the move has been read.
    private static async Task RemoveOldHubLabelsAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyDictionary<string, string>? names, DateTime now, ILogger log, CancellationToken ct)
    {
        var pending = await db.Classifications.Where(c => c.CleanupPending)
            .Join(db.Messages.Where(m => m.AccountId == accountId), c => c.MessageId, m => m.Id, (c, m) => new { Classification = c, Message = m })
            .ToListAsync(ct);
        if (pending.Count == 0) return;

        names ??= await mailbox.ListLabelsAsync(ct);
        var changes = new List<MessageLabelChange>();
        foreach (var (classification, message) in pending.Where(p => !p.Message.IsDeleted).Select(p => (p.Classification, p.Message)))
        {
            var old = AccountSync.LabelsOf(message)
                .Where(id => names.GetValueOrDefault(id) is { } name && Categories.Of(name) is not null && !Categories.SameLabel(name, classification.LabelPath))
                .ToArray();
            if (old.Length > 0) changes.Add(new MessageLabelChange(message, [], old));
        }
        foreach (var message in await ApplyChangesAsync(db, accountId, mailbox, changes, ActionReasons.UserMoved, null, now, ct))
            LogRefused(log, message, null);
        foreach (var p in pending) p.Classification.CleanupPending = false;
        await db.SaveChangesAsync(ct);
    }

    #endregion
}
