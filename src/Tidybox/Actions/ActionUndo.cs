using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Actions;

public sealed record UndoOutcome(int Undone, int Skipped);

public sealed record LabelInverse(string[] AddLabelIds, string[] RemoveLabelIds)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static LabelInverse Of(ActionLog entry) => JsonSerializer.Deserialize<LabelInverse>(entry.InverseJson, Web) ?? new([], []);
}

public static class ActionUndo
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);

    public static bool CanUndo(ActionLog entry, DateTime now) =>
        ActionReasons.CanUndo(entry.Reason) && entry.UndoneAtUtc is null && entry.ExecutedAtUtc > now - Window;

    // D9: puts back the labels the action changed and the category the mail had, then marks the mail as the user's choice
    // so no rule files it again. Mail changed since (moved by hand, filed by another rule) keeps its newer state.
    public static async Task<UndoOutcome> UndoAsync(TidyboxDb db, ActionLog entry, IMailbox mailbox, DateTime now, CancellationToken ct)
    {
        var inverse = LabelInverse.Of(entry);
        var gmailIds = JsonSerializer.Deserialize<string[]>(entry.GmailIdsJson) ?? [];
        var before = entry.BeforeJson is null ? [] : JsonSerializer.Deserialize<Dictionary<string, ClassificationBefore>>(entry.BeforeJson) ?? [];
        var messages = await db.Messages
            .Where(m => m.AccountId == entry.AccountId && !m.IsDeleted && EF.Parameter(gmailIds).Contains(m.GmailId)).ToListAsync(ct);
        var messageIds = messages.Select(m => m.Id).ToList();
        var classifications = await db.Classifications
            .Where(c => EF.Parameter(messageIds).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);

        var add = await LiveLabelsAsync(mailbox, inverse.AddLabelIds, before.Values.Select(b => b.LabelPath), ct);
        var work = new List<(MessageLabelChange, Classification, ClassificationBefore?)>();
        foreach (var message in messages)
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            if (classification is null || !StillAsLeft(classification, entry)) continue;

            var current = ClassificationBefore.Of(classification);
            var was = before.GetValueOrDefault(message.GmailId);
            classification = RuleRunner.Track(db, classification, message.Id, now);
            (classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.NoAi) =
                (was?.Category, was?.LabelPath, ClassificationSource.User, null, was?.NoAi ?? false);
            // The whole inverse, not a diff against stored labels: those can lag Gmail by a round, and Gmail
            // ignores adding a label a message has or removing one it lacks.
            var change = new MessageLabelChange(message, add, inverse.RemoveLabelIds, entry.LabelPath);
            work.Add((change, classification, current));
        }

        var refused = await RuleRunner.ApplyOrRestoreAsync(db, entry.AccountId, mailbox, work, ActionReasons.Undo, entry.RuleId, now, ct);
        // Gmail refused it all: nothing changed, so Hoàn tác stays for another try.
        if (work.Count == 0 || refused.Count < work.Count) entry.UndoneAtUtc = now;
        await db.SaveChangesAsync(ct);
        return new UndoOutcome(work.Count - refused.Count, gmailIds.Length - work.Count + refused.Count);
    }

    // The old Hub label was emptied by the action and then deleted (LabelPrune): it comes back under its name.
    private static async Task<string[]> LiveLabelsAsync(IMailbox mailbox, string[] ids, IEnumerable<string?> paths, CancellationToken ct)
    {
        if (!ids.Any(RuleRunner.IsUserLabel)) return ids;
        var names = await mailbox.ListLabelsAsync(ct);
        var gone = ids.Where(id => RuleRunner.IsUserLabel(id) && !names.ContainsKey(id)).ToList();
        var path = paths.OfType<string>().Distinct().ToList();
        if (gone.Count != 1 || path.Count != 1) return ids;
        var recreated = await mailbox.EnsureLabelAsync(path[0], ct);
        return [.. ids.Select(id => id == gone[0] ? recreated : id)];
    }

    private static bool StillAsLeft(Classification classification, ActionLog entry) =>
        classification.Source == entry.Reason switch
        {
            ActionReasons.Ai or ActionReasons.SameKind or ActionReasons.Service => ClassificationSource.Ai,
            ActionReasons.Review => ClassificationSource.User,
            _ => ClassificationSource.Rule,
        }
        && classification.RuleId == entry.RuleId
        && (entry.LabelPath is null || Categories.SameLabel(classification.LabelPath, entry.LabelPath));
}
