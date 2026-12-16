using System.Text.Json;
using Google;
using Microsoft.EntityFrameworkCore;
using Tidybox.Actions;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

public static partial class RuleRunner
{
    #region Ghi thay đổi nhãn lên Gmail

    // Log first, then change Gmail: a crash in between leaves a log row for a change that may not have landed,
    // never a change without a row. Only the labels that really change are sent and logged, so undo restores exactly.
    // Returns the messages Gmail refused (400/404): their log rows are removed and their stored labels left unchanged.
    public static async Task<IReadOnlyList<Message>> ApplyChangesAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyList<MessageLabelChange> changes, string reason, int? ruleId,
        DateTime now, CancellationToken ct)
    {
        var refused = new List<Message>();
        var groups = changes
            .Where(c => c.Add.Count + c.Remove.Count > 0)
            .GroupBy(c => $"{string.Join(',', c.Add)}|{string.Join(',', c.Remove)}");
        foreach (var group in groups)
        foreach (var chunk in group.Chunk(MaxBatch))
        {
            if (await TryApplyAsync(db, accountId, mailbox, chunk, reason, ruleId, now, ct)) continue;
            if (chunk.Length == 1)
            {
                refused.Add(chunk[0].Message);
                continue;
            }
            // One bad id (a message deleted meanwhile) fails the whole batch, so the rest go one at a time.
            foreach (var change in chunk)
                if (!await TryApplyAsync(db, accountId, mailbox, [change], reason, ruleId, now, ct)) refused.Add(change.Message);
        }
        return refused;
    }

    private static async Task<bool> TryApplyAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, MessageLabelChange[] chunk, string reason, int? ruleId, DateTime now, CancellationToken ct)
    {
        var (add, remove) = (chunk[0].Add, chunk[0].Remove);
        var ids = chunk.Select(c => c.Message.GmailId).ToArray();
        var before = chunk.Where(c => c.Before is not null).ToDictionary(c => c.Message.GmailId, c => c.Before!);
        var entry = new ActionLog
        {
            AccountId = accountId,
            GmailIdsJson = JsonSerializer.Serialize(ids),
            InverseJson = JsonSerializer.Serialize(new { addLabelIds = remove, removeLabelIds = add }),
            Reason = reason,
            RuleId = ruleId,
            ExecutedAtUtc = now,
            LabelPath = chunk[0].LabelPath,
            BeforeJson = before.Count == 0 ? null : JsonSerializer.Serialize(before),
            Unconfirmed = true,
        };
        db.ActionLogs.Add(entry);
        await db.SaveChangesAsync(ct);
        try
        {
            await mailbox.BatchModifyAsync(ids, add, remove, ct);
        }
        catch (GoogleApiException ex) when ((int)ex.HttpStatusCode is >= 400 and < 500)
        {
            db.ActionLogs.Remove(entry);
            await db.SaveChangesAsync(CancellationToken.None);
            if (AccountSync.FailsOnlyThisMessage(ex)) return false;
            throw;
        }
        foreach (var change in chunk)
            change.Message.LabelIdsJson = JsonSerializer.Serialize(AccountSync.LabelsOf(change.Message).Except(remove).Concat(add).Distinct());
        entry.Unconfirmed = false;
        await db.SaveChangesAsync(CancellationToken.None);
        return true;
    }

    // Runs after history has updated the stored labels, under the account lock, so no call is still in flight.
    // A row whose change shows on any of its messages landed; one that shows on none never did and is dropped,
    // since its messages are retried under a new row.
    public static async Task ConfirmPendingAsync(TidyboxDb db, string accountId, CancellationToken ct)
    {
        var pending = await db.ActionLogs.Where(l => l.AccountId == accountId && l.Unconfirmed && l.UndoneAtUtc == null).ToListAsync(ct);
        if (pending.Count == 0) return;

        foreach (var entry in pending)
        {
            var ids = JsonSerializer.Deserialize<string[]>(entry.GmailIdsJson) ?? [];
            // Tracked on purpose: the labels this round read from history are not saved yet.
            var messages = await db.Messages
                .Where(m => m.AccountId == accountId && EF.Parameter(ids).Contains(m.GmailId)).ToListAsync(ct);
            var inverse = LabelInverse.Of(entry);
            var change = (Message m) => new MessageLabelChange(m, inverse.RemoveLabelIds, inverse.AddLabelIds);
            if (messages.Any(m => Landed(change(m)))) entry.Unconfirmed = false;
            else db.ActionLogs.Remove(entry);
        }
        await db.SaveChangesAsync(ct);
    }

    // Classifications are saved with the first log row, before every batch has reached Gmail. When a later batch fails,
    // the ones Gmail never confirmed go back, so the database matches Gmail and the action can be retried.
    internal static async Task<IReadOnlyList<Message>> ApplyOrRestoreAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyList<(MessageLabelChange Change, Classification Classification, ClassificationBefore? Before)> work,
        string reason, int? ruleId, DateTime now, CancellationToken ct)
    {
        IReadOnlyList<Message> refused;
        try
        {
            refused = await ApplyChangesAsync(db, accountId, mailbox, [.. work.Select(w => w.Change)], reason, ruleId, now, ct);
        }
        catch
        {
            foreach (var (_, classification, before) in work.Where(w => !Landed(w.Change)))
                Restore(db, classification, before);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        var refusedSet = refused.ToHashSet();
        foreach (var (_, classification, before) in work.Where(w => refusedSet.Contains(w.Change.Message)))
            Restore(db, classification, before);
        return refused;
    }

    #endregion

    #region Phân loại đi kèm thay đổi

    // Only what really changes, so undo puts back exactly that.
    internal static MessageLabelChange Diff(Message message, IEnumerable<string> add, IEnumerable<string> remove)
    {
        var labels = AccountSync.LabelsOf(message);
        return new MessageLabelChange(message, [.. add.Except(labels)], [.. remove.Intersect(labels)]);
    }

    internal static Classification Track(TidyboxDb db, Classification? classification, long messageId, DateTime now)
    {
        if (classification is null)
        {
            classification = new Classification { MessageId = messageId };
            db.Classifications.Add(classification);
        }
        classification.UpdatedAtUtc = now;
        return classification;
    }

    internal static void Restore(TidyboxDb db, Classification classification, ClassificationBefore? before)
    {
        if (before is null)
        {
            db.Classifications.Remove(classification);
            return;
        }
        (classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.NoAi) =
            (before.Category, before.LabelPath, before.Source, before.RuleId, before.NoAi);
    }

    // The stored labels already show the change: Gmail confirmed it, or the message was already that way.
    internal static bool Landed(MessageLabelChange change)
    {
        var labels = AccountSync.LabelsOf(change.Message);
        return change.Add.All(labels.Contains) && !change.Remove.Any(labels.Contains);
    }

    #endregion
}
