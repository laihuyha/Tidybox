using Microsoft.EntityFrameworkCore;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Resort;
using Tidybox.Sync;

namespace Tidybox.Accounts;

public sealed record CoverageReport(int All, int Inbox, int InboxUnlabelled, int ArchivedUnlabelled, IReadOnlyDictionary<string, int> Causes);

// Gmail mail that carries no label of the person's at all, set against what Tidybox knows of it, one cause per message.
// Read-only, and only ids and counts: no subject or sender leaves this.
public static class Coverage
{
    public const string AllQuery = "-in:sent -in:drafts -in:spam -in:trash";
    public const string InboxQuery = "in:inbox";
    public const string InboxUnlabelledQuery = "in:inbox has:nouserlabels";
    public const string ArchivedUnlabelledQuery = "-in:inbox -in:sent -in:drafts -in:spam -in:trash has:nouserlabels";
    public const string NotStored = "a:not-stored";

    public static async Task<CoverageReport> MeasureAsync(TidyboxDb db, Account account, IMailbox mailbox, AiOptions ai, CancellationToken ct)
    {
        var all = await IdsAsync(mailbox, AllQuery, ct);
        var inbox = await IdsAsync(mailbox, InboxQuery, ct);
        var inboxUnlabelled = await IdsAsync(mailbox, InboxUnlabelledQuery, ct);
        var archivedUnlabelled = await IdsAsync(mailbox, ArchivedUnlabelledQuery, ct);
        var causes = await CausesAsync(db, account, ai, [.. inboxUnlabelled.Concat(archivedUnlabelled).Distinct()], ct);
        return new CoverageReport(all.Count, inbox.Count, inboxUnlabelled.Count, archivedUnlabelled.Count, causes);
    }

    private static async Task<List<string>> IdsAsync(IMailbox mailbox, string query, CancellationToken ct)
    {
        var ids = new List<string>();
        string? page = null;
        do
        {
            var found = await mailbox.ListMessageIdsAsync(query, page, ct);
            ids.AddRange(found.Ids);
            page = found.NextPageToken;
        } while (page is not null);
        return ids;
    }

    private static async Task<IReadOnlyDictionary<string, int>> CausesAsync(
        TidyboxDb db, Account account, AiOptions ai, string[] unlabelled, CancellationToken ct)
    {
        var stored = await db.Messages.AsNoTracking().Where(m => m.AccountId == account.Id && EF.Parameter(unlabelled).Contains(m.GmailId))
            .ToDictionaryAsync(m => m.GmailId, ct);
        var ids = stored.Values.Select(m => m.Id).ToArray();
        var classifications = await db.Classifications.AsNoTracking().Where(c => EF.Parameter(ids).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        var jobs = await db.AiJobs.AsNoTracking().Where(j => EF.Parameter(ids).Contains(j.MessageId)).ToDictionaryAsync(j => j.MessageId, j => j.State, ct);
        var waiting = (await db.ResortJobs.AsNoTracking()
                .Where(j => j.AccountId == account.Id && j.State == ResortState.Done && j.AppliedAtUtc == null).ToListAsync(ct))
            .SelectMany(Resorter.MatchesOf).SelectMany(m => m.MessageIds).ToHashSet();
        var aiOn = ai.IsOn(account);

        return unlabelled
            .Select(id => stored.GetValueOrDefault(id) is { } m
                ? CauseOf(m, classifications.GetValueOrDefault(m.Id), jobs.TryGetValue(m.Id, out var job) ? job : null, waiting.Contains(m.Id), aiOn)
                : NotStored)
            .GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
    }

    public static string CauseOf(Message message, Classification? classification, AiJobState? job, bool resortWaiting, bool aiOn) => message switch
    {
        { IsDeleted: true } => "g:flagged-deleted",
        _ when classification?.LabelPath is not null => "f:filed-in-db-not-in-gmail",
        _ when classification is { Source: ClassificationSource.User } => "g:user-removed",
        _ when resortWaiting => "b:resort-not-applied",
        _ when job is AiJobState.NeedsReview or AiJobState.Failed => "c:waiting-review",
        _ when job is AiJobState.Queued or AiJobState.Running or AiJobState.Ready => "g:ai-in-progress",
        _ when !aiOn => "e:ai-off",
        _ when !AiQueue.MaySend(message) => "d:code-like",
        _ => $"g:{message.State}/{job?.ToString() ?? "no-job"}",
    };
}
