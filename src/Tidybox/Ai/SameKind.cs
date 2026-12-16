using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Ai;

public sealed record Filed(long MessageId, string AccountId, string Sender, string Kind, string Category, ClassificationSource Source);

public sealed record SameKindMove(long MessageId, string AccountId, string From, string To);

public sealed record SplitSender(string Sender, int Total, int ByAi, IReadOnlyList<(string Category, int Count)> Groups);

// Mail of one kind goes to one group: one sender, one subject once its numbers are out ("Sao kê tháng 11/2026" and
// "Sao kê tháng 12/2026" are one kind). A kind has settled when at least 3 of its other mails are filed and 80% sit in one group.
public static partial class SameKind
{
    public const string Model = "same-kind", KeptFlag = "split-ok:";
    public const int MinMails = 3;
    public const double MinShare = 0.8;

    public static string KindOf(string sender, string? subject) =>
        $"{sender}|{Spaces().Replace(Digits().Replace(Categories.Fold(subject ?? ""), "#"), " ").Trim()}";

    public static string? Settled(IReadOnlyCollection<string> categories)
    {
        if (categories.Count < MinMails) return null;
        var top = categories.GroupBy(c => c).MaxBy(g => g.Count())!;
        return top.Count() >= categories.Count * MinShare ? top.Key : null;
    }

    // Mail filed now, by the AI, a rule or by hand; senders null = every sender. The AI's label on mail it is judging again
    // (a rerun) does not count, so an old answer cannot vote for itself.
    public static async Task<IReadOnlyList<Filed>> FiledAsync(TidyboxDb db, IReadOnlyCollection<string>? senders, CancellationToken ct)
    {
        // The mail RulePreview.Eligible lets a move touch: what sits in trash or spam is filed nowhere and moves nowhere.
        var messages = db.Messages.Where(m => !m.IsDeleted && m.IsInbound && m.FromAddress != null
            && !m.LabelIdsJson.Contains("\"TRASH\"") && !m.LabelIdsJson.Contains("\"SPAM\""));
        if (senders is not null) messages = messages.Where(m => EF.Parameter(senders).Contains(m.FromAddress!));
        var rows = await db.Classifications.AsNoTracking()
            .Where(c => c.Category != null && !(c.Source == ClassificationSource.Ai && db.AiJobs.Any(j => j.MessageId == c.MessageId
                && (j.State == AiJobState.Queued || j.State == AiJobState.Running || j.State == AiJobState.Ready
                    || j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed))))
            .Join(messages, c => c.MessageId, m => m.Id, (c, m) => new { m.Id, m.AccountId, m.FromAddress, m.Subject, c.Category, c.Source })
            .ToListAsync(ct);
        return [.. rows.Select(r => new Filed(r.Id, r.AccountId, r.FromAddress!, KindOf(r.FromAddress!, r.Subject), r.Category!, r.Source))];
    }

    // Mail the AI filed apart from the rest of its kind, and the group the kind settled on.
    public static IReadOnlyList<SameKindMove> Plan(IReadOnlyList<Filed> filed)
    {
        var index = new KindIndex(filed);
        return [.. filed.Where(f => f.Source == ClassificationSource.Ai)
            .Select(f => (f, To: index.Settled(f.MessageId, f.Kind).Category))
            .Where(p => p.To is not null && p.To != p.f.Category)
            .Select(p => new SameKindMove(p.f.MessageId, p.f.AccountId, p.f.Category, p.To!))];
    }

    // Senders whose mail sits in more than one group, rules aside (a rule is a choice already made) and senders kept split.
    public static IReadOnlyList<SplitSender> Split(IReadOnlyList<Filed> filed, IReadOnlySet<string> kept) =>
        [.. filed.Where(f => f.Source != ClassificationSource.Rule && !kept.Contains(f.Sender))
            .GroupBy(f => f.Sender)
            .Where(g => g.Select(f => f.Category).Distinct().Count() > 1)
            .Select(g => new SplitSender(g.Key, g.Count(), g.Count(f => f.Source == ClassificationSource.Ai),
                [.. g.GroupBy(f => f.Category).Select(c => (c.Key, c.Count())).OrderByDescending(c => c.Item2)]))
            .OrderByDescending(s => s.Total)];

    // The review screen's suggestion follows the kind where it settled, so "Đúng cả" files a kind one way. Returns how many changed.
    public static async Task<int> SuggestAsync(TidyboxDb db, bool save, DateTime now, CancellationToken ct)
    {
        var pending = await db.AiJobs.Where(j => j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed)
            .Join(db.Messages.Where(m => m.FromAddress != null), j => j.MessageId, m => m.Id, (j, m) => new { Job = j, m.Id, m.FromAddress, m.Subject })
            .ToListAsync(ct);
        if (pending.Count == 0) return 0;
        var index = new KindIndex(await FiledAsync(db, [.. pending.Select(p => p.FromAddress!).Distinct()], ct));
        var changed = 0;
        foreach (var p in pending)
        {
            var (settled, count) = index.Settled(p.Id, KindOf(p.FromAddress!, p.Subject));
            if (settled is null || settled == p.Job.Category) continue;
            changed++;
            if (!save) continue;
            Decide(p.Job, settled, count, now);
            p.Job.State = AiJobState.NeedsReview;
        }
        if (save) await db.SaveChangesAsync(ct);
        return changed;
    }

    public static string ReasonFor(int count, string category) => $"Cùng loại với {count} thư đã ở nhóm {category}";

    private static void Decide(AiJob job, string category, int count, DateTime now) =>
        (job.Category, job.Confidence, job.Action, job.Reason, job.Model, job.Error, job.FinishedAtUtc) =
            (category, 1, "none", ReasonFor(count, category), Model, null, now);

    // Takes the old Hub label off and puts the kind's one on; logged as same-kind so Nhật ký can undo it.
    // Returns the labels taken off, for LabelPrune.
    public static async Task<(ApplyOutcome Outcome, IReadOnlyList<string> Removed)> MoveAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyList<SameKindMove> moves, DateTime now, ILogger log, CancellationToken ct,
        string reason = ActionReasons.SameKind)
    {
        var target = moves.Where(m => m.AccountId == accountId).ToDictionary(m => m.MessageId, m => m.To);
        var ids = target.Keys.ToList();
        var messages = await db.Messages.Where(m => m.AccountId == accountId && EF.Parameter(ids).Contains(m.Id)).ToListAsync(ct);
        var classifications = await db.Classifications.Where(c => EF.Parameter(ids).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        var hub = await HubFiling.LoadAsync(db, mailbox, listLabels: true, ct);
        var work = new List<(MessageLabelChange Change, Classification, ClassificationBefore?)>();
        var skipped = ids.Count - messages.Count;
        foreach (var message in messages)
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            var category = target[message.Id];
            var path = hub.PathOf(category, message);
            // Changed since the plan: filed by hand or by a rule, or already under that label.
            if (classification is not { Source: ClassificationSource.Ai, Category: not null } || classification.LabelPath == path
                || !RulePreview.Eligible(message, classification))
            {
                skipped++;
                continue;
            }
            var labelId = await hub.LabelIdAsync(path, ct);
            var previousHub = hub.PreviousHub(message, labelId);
            var before = ClassificationBefore.Of(classification);
            classification = RuleRunner.Track(db, classification, message.Id, now);
            (classification.Category, classification.LabelPath, classification.Confidence) = (category, path, null);
            work.Add((RuleRunner.Diff(message, [labelId], previousHub) with { LabelPath = path, Before = before }, classification, before));
        }

        var refused = (await RuleRunner.ApplyOrRestoreAsync(db, accountId, mailbox, work, reason, null, now, ct)).ToHashSet();
        foreach (var message in refused)
            log.LogWarning("Gmail refused the same-kind label for message {MessageId}; left as it is", message.GmailId);
        await db.SaveChangesAsync(ct);
        var removed = work.Where(w => !refused.Contains(w.Change.Message)).SelectMany(w => w.Change.Remove).Distinct().ToList();
        return (new ApplyOutcome(work.Count - refused.Count, skipped + refused.Count), removed);
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

// The message itself never counts, so a mail already filed is judged by the others of its kind.
public sealed class KindIndex(IReadOnlyList<Filed> filed)
{
    private readonly ILookup<string, Filed> _byKind = filed.ToLookup(f => f.Kind);
    private readonly ILookup<string, Filed> _bySender = filed.ToLookup(f => f.Sender);

    public (string? Category, int Count) Settled(long messageId, string kind)
    {
        var others = _byKind[kind].Where(f => f.MessageId != messageId).Select(f => f.Category).ToList();
        return (SameKind.Settled(others), others.Count);
    }

    public IReadOnlyDictionary<string, int> SenderGroups(long messageId, string sender) =>
        _bySender[sender].Where(f => f.MessageId != messageId).GroupBy(f => f.Category).ToDictionary(g => g.Key, g => g.Count());
}
