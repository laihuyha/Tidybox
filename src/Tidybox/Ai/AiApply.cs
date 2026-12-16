using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Ai;

public sealed record ReviewPick(long JobId, string Category);

// One resort's account and date range.
public sealed record AiScope(string AccountId, DateTime? FromUtc, DateTime ToUtc);

public static class AiApply
{
    public const string GmailRefused = "Gmail từ chối gắn nhãn (thư có thể đã bị xoá hoặc chuyển đi). Chọn lại nhóm hoặc bỏ qua.";

    // Stored mail no rule files and nobody filed: queued behind new mail, never mail a rule matches (D18).
    public static async Task<int> BackfillAsync(
        TidyboxDb db, AiOptions options, RuleOptions ruleOptions, DateTime now, CancellationToken ct, AiScope? scope = null)
    {
        var candidates = await BackfillCandidatesAsync(db, options, ruleOptions, scope, ct);
        foreach (var message in candidates) AiQueue.Add(db, message, AiPriority.Backfill, now);
        await db.SaveChangesAsync(ct);
        return candidates.Count;
    }

    public static async Task<List<Message>> BackfillCandidatesAsync(
        TidyboxDb db, AiOptions options, RuleOptions ruleOptions, AiScope? scope, CancellationToken ct, bool track = true)
    {
        var on = (await db.Accounts.AsNoTracking().ToListAsync(ct))
            .Where(a => options.IsOn(a) && (scope is null || a.Id == scope.AccountId)).Select(a => a.Id).ToList();
        if (on.Count == 0) return [];
        var query = db.Messages.Where(m => EF.Parameter(on).Contains(m.AccountId) && m.IsInbound && !m.IsDeleted && m.State == MessageState.NoMatch
                                           && !db.AiJobs.Any(j => j.MessageId == m.Id));
        if (scope is { FromUtc: var from, ToUtc: var to })
            query = query.Where(m => m.InternalDateUtc < to && (from == null || m.InternalDateUtc >= from));
        var stored = await (track ? query : query.AsNoTracking()).ToListAsync(ct);
        var ids = stored.Select(m => m.Id).ToList();
        var classifications = await db.Classifications.AsNoTracking()
            .Where(c => EF.Parameter(ids).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        var rules = await CompiledRule.LoadEnabledAsync(db, ct);

        return [.. stored.Where(message =>
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            if (!RulePreview.Eligible(message, classification) || classification?.Category is not null || !AiQueue.MaySend(message)) return false;
            return !RulePreview.ForRules(message, classification) || RuleEngine.FirstMatch(rules, MailFacts.Of(message), ruleOptions.PaymentKeywords) is null;
        })];
    }

    // Mail of these accounts the AI filed, or still offers for review, goes through the AI again (Backfill) so a new prompt
    // judges it; its labels stay until a result is applied. Rules' and the user's choices, and mail the user skipped, stay out.
    // Queued kind by kind, so one kind lands in one batch and the model files it one way.
    public static async Task<int> RerunAsync(
        TidyboxDb db, IReadOnlyCollection<string> accountIds, RuleOptions ruleOptions, DateTime now, CancellationToken ct)
    {
        var messages = await db.Messages
            .Where(m => EF.Parameter(accountIds).Contains(m.AccountId) && m.IsInbound && !m.IsDeleted && m.State != MessageState.New)
            .ToListAsync(ct);
        var ids = messages.Select(m => m.Id).ToList();
        var classifications = await db.Classifications.AsNoTracking().Where(c => EF.Parameter(ids).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        var jobs = (await db.AiJobs.Where(j => EF.Parameter(ids).Contains(j.MessageId)).ToListAsync(ct)).ToLookup(j => j.MessageId);
        var rules = await CompiledRule.LoadEnabledAsync(db, ct);

        var queued = 0;
        foreach (var message in messages.OrderBy(m => SameKind.KindOf(m.FromAddress ?? "", m.Subject), StringComparer.Ordinal).ThenBy(m => m.Id))
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            var old = jobs[message.Id].ToList();
            if (!RulePreview.Eligible(message, classification) || !AiQueue.MaySend(message)
                || old.Any(j => j.ReviewedAtUtc is not null || j.State is AiJobState.Queued or AiJobState.Running)) continue;
            if (classification is { Category: not null, Source: not ClassificationSource.Ai }) continue;
            if (classification?.Category is null && RuleEngine.FirstMatch(rules, MailFacts.Of(message), ruleOptions.PaymentKeywords) is not null) continue;

            db.AiJobs.RemoveRange(old);
            var state = message.State;
            AiQueue.Add(db, message, AiPriority.Backfill, now);
            if (classification?.Category is not null) message.State = state;
            queued++;
        }
        await db.SaveChangesAsync(ct);
        return queued;
    }

    // The AI's own answers: sure ones only, never payment mail put in junk or ads (D15, D16). readyOnly = the sync round's auto-label.
    // removed collects the Hub labels taken off mail the AI had filed elsewhere, for LabelPrune.
    public static async Task<ApplyOutcome> ApplyAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, double minConfidence, AiOptions options, IReadOnlyList<string> paymentKeywords,
        DateTime now, ILogger log, CancellationToken ct, bool readyOnly = false, ICollection<string>? removed = null)
    {
        var jobs = db.AiJobs.Where(j => j.State == AiJobState.Ready || (!readyOnly && j.State == AiJobState.NeedsReview));
        var pairs = await jobs.Where(j => j.Confidence >= minConfidence && j.Category != null)
            .Join(db.Messages.Where(m => m.AccountId == accountId), j => j.MessageId, m => m.Id, (j, m) => new { Job = j, Message = m })
            .ToListAsync(ct);
        if (pairs.Count == 0) return new ApplyOutcome(0, 0);

        var sure = options with { AutoApplyMinConfidence = minConfidence };
        var picks = pairs.Where(p => AiRunner.IsSure(p.Message, p.Job.Category!, p.Job.Confidence ?? 0, sure, paymentKeywords))
            .Select(p => (p.Job, p.Message, p.Job.Category!)).ToList();
        var outcome = await LabelAsync(db, accountId, mailbox, picks, ClassificationSource.Ai, ActionReasons.Ai, now, log, removed, ct);
        return outcome with { Skipped = outcome.Skipped + pairs.Count - picks.Count };
    }

    // D14: the user's decision on the review screen, kept on the job so the screen can show how often the AI was right.
    public static async Task<ApplyOutcome> ReviewAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyList<ReviewPick> decisions, DateTime now, ILogger log, CancellationToken ct,
        ICollection<string>? removed = null)
    {
        var chosen = decisions.ToDictionary(d => d.JobId, d => d.Category);
        var ids = chosen.Keys.ToList();
        var pairs = await db.AiJobs.Where(j => EF.Parameter(ids).Contains(j.Id) && (j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed))
            .Join(db.Messages.Where(m => m.AccountId == accountId), j => j.MessageId, m => m.Id, (j, m) => new { Job = j, Message = m })
            .ToListAsync(ct);
        var picks = pairs.Select(p => (p.Job, p.Message, chosen[p.Job.Id])).ToList();
        var outcome = await LabelAsync(db, accountId, mailbox, picks, ClassificationSource.User, ActionReasons.Review, now, log, removed, ct);
        return outcome with { Skipped = outcome.Skipped + ids.Count - pairs.Count };
    }

    // Reviewed without a label: the mail stays as it is and leaves the review list.
    public static async Task<int> SkipAsync(TidyboxDb db, IReadOnlyList<long> jobIds, DateTime now, CancellationToken ct)
    {
        var pairs = await db.AiJobs.Where(j => EF.Parameter(jobIds).Contains(j.Id) && (j.State == AiJobState.NeedsReview || j.State == AiJobState.Failed))
            .Join(db.Messages, j => j.MessageId, m => m.Id, (j, m) => new { Job = j, Message = m })
            .ToListAsync(ct);
        foreach (var (job, message) in pairs.Select(p => (p.Job, p.Message)))
        {
            (job.State, job.FinishedAtUtc, job.ReviewedAtUtc, job.ReviewedCategory) = (AiJobState.Done, now, now, null);
            if (message.State == MessageState.AiQueued) message.State = MessageState.Skipped;
        }
        await db.SaveChangesAsync(ct);
        return pairs.Count;
    }

    // Adds the Hub label only (no read, no important, no archive), logged so Nhật ký can undo it (D24). Mail the AI filed
    // before (a rerun) loses its old Hub label; mail a rule or the user filed keeps theirs.
    private static async Task<ApplyOutcome> LabelAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, IReadOnlyList<(AiJob Job, Message Message, string Category)> picks,
        ClassificationSource source, string reason, DateTime now, ILogger log, ICollection<string>? removed, CancellationToken ct)
    {
        if (picks.Count == 0) return new ApplyOutcome(0, 0);
        var messageIds = picks.Select(p => p.Message.Id).ToList();
        var classifications = await db.Classifications
            .Where(c => EF.Parameter(messageIds).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        var hub = await HubFiling.LoadAsync(db, mailbox, picks.Any(p => classifications.GetValueOrDefault(p.Message.Id)?.Category is not null), ct);
        var reviewed = source == ClassificationSource.User;
        var work = new List<(MessageLabelChange, Classification, ClassificationBefore?)>();
        var labelled = new List<(AiJob Job, Message Message, string Category)>();
        var skipped = 0;
        foreach (var (job, message, category) in picks)
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            // Filed meanwhile (by hand in Gmail, or by a rule): that choice stands.
            if (!RulePreview.Eligible(message, classification) || classification is { Category: not null, Source: not ClassificationSource.Ai }
                || !Categories.IsKnown(category))
            {
                (job.State, job.FinishedAtUtc) = (AiJobState.Skipped, now);
                if (message.State == MessageState.AiQueued) message.State = MessageState.NoMatch;
                skipped++;
                continue;
            }

            var path = hub.PathOf(category, message);
            var labelId = await hub.LabelIdAsync(path, ct);
            var before = ClassificationBefore.Of(classification);
            classification = RuleRunner.Track(db, classification, message.Id, now);
            (classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.Confidence, classification.Action) =
                (category, path, source, null, reviewed ? null : job.Confidence, job.Action);
            work.Add((RuleRunner.Diff(message, [labelId], hub.PreviousHub(message, labelId)) with { LabelPath = path, Before = before }, classification, before));
            labelled.Add((job, message, category));
        }

        var refused = (await RuleRunner.ApplyOrRestoreAsync(db, accountId, mailbox, work, reason, null, now, ct)).ToHashSet();
        foreach (var id in work.Where(w => !refused.Contains(w.Item1.Message)).SelectMany(w => w.Item1.Remove)) removed?.Add(id);
        foreach (var (job, message, category) in labelled)
        {
            if (refused.Contains(message))
            {
                // Left Ready, the next sync round would send it again every 15 seconds; review shows why it stopped.
                (job.State, job.Error) = (AiJobState.NeedsReview, GmailRefused);
                log.LogWarning("Gmail refused the {Reason} label for message {MessageId}; it waits in review", reason, message.GmailId);
                continue;
            }
            (job.State, job.FinishedAtUtc) = (AiJobState.Done, now);
            if (reviewed) (job.ReviewedAtUtc, job.ReviewedCategory) = (now, category);
            message.State = MessageState.Ruled;
        }
        await db.SaveChangesAsync(ct);
        return new ApplyOutcome(labelled.Count - refused.Count, skipped + refused.Count);
    }
}
