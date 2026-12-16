using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

// Rules on new mail. Manual Hub moves: RuleRunner.ManualEdits.cs; writing label changes to Gmail: RuleRunner.LabelChanges.cs.
public static partial class RuleRunner
{
    #region Khai báo

    internal const string Important = "IMPORTANT", Unread = "UNREAD";
    private const int MaxBatch = 1000;
    internal static readonly string[] NotForRules = ["SPAM", "TRASH"];

    #endregion

    #region Luật cho thư mới

    public static async Task ApplyRulesAsync(
        TidyboxDb db, Account account, IMailbox mailbox, RuleOptions options, DateTime now, ILogger log, CancellationToken ct)
    {
        if (account.RulesPausedUntilUtc > now) return;
        var pending = await db.Messages.Where(m => m.AccountId == account.Id && m.State == MessageState.New)
            .OrderBy(m => m.InternalDateUtc).ToListAsync(ct);
        if (pending.Count == 0) return;

        var pendingIds = pending.Select(m => m.Id).ToList();
        var classifications = await db.Classifications
            .Where(c => EF.Parameter(pendingIds).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        var labelNames = pending.Any(m => AccountSync.LabelsOf(m).Any(IsUserLabel)) ? await mailbox.ListLabelsAsync(ct) : null;
        var rules = await CompiledRule.LoadEnabledAsync(db, ct);
        var aiOn = await AiQueue.AcceptsNewMailAsync(db, account, options.Ai, ct);

        var matches = new List<(Message Message, Rule Rule)>();
        foreach (var message in pending)
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            if (!message.IsInbound || message.IsDeleted || classification?.Source == ClassificationSource.User
                || AccountSync.LabelsOf(message).Any(NotForRules.Contains))
            {
                message.State = MessageState.Skipped;
                continue;
            }
            // Mail that arrives already under a Hub category (a Gmail filter, or the user was quicker) keeps that choice.
            if (HubLabelName(message, labelNames) is { } filed && Categories.Of(filed) != classification?.Category)
            {
                classification = Track(db, classification, message.Id, now);
                (classification.Category, classification.LabelPath, classification.Source, classification.RuleId) =
                    (Categories.Of(filed), filed, ClassificationSource.User, null);
                message.State = MessageState.Skipped;
                continue;
            }
            var rule = ClaudeLoginRule.SubjectMatches(message.Subject) ? null : RuleEngine.FirstMatch(rules, MailFacts.Of(message), options.PaymentKeywords);
            if (rule is not null) matches.Add((message, rule.Rule));
            else if (aiOn && AiQueue.MaySend(message)) AiQueue.Add(db, message, AiPriority.New, now);
            else message.State = MessageState.NoMatch;
            log.LogDebug("Rules: message {MessageId} -> {State} (rule {RuleId})", message.Id, message.State, rule?.Rule.Id);
        }
        log.LogInformation("Rules for {AccountId}: {Pending} new, {Matched} matched, {ToAi} to AI, {NoMatch} no match, {Skipped} skipped",
            account.Id, pending.Count, matches.Count, pending.Count(m => m.State == MessageState.AiQueued),
            pending.Count(m => m.State == MessageState.NoMatch), pending.Count(m => m.State == MessageState.Skipped));

        // D7: past the hourly cap the account's rules stop until resumed by hand; unapplied matches stay New for then.
        // Each message counts once; mail retried after a Gmail timeout kept its log row and does not count against itself.
        var ruled = await RuledSinceAsync(db, account, now, ct);
        ruled.ExceptWith(matches.Select(m => m.Message.GmailId));
        var room = Math.Max(0, options.HourlyCap - ruled.Count);
        if (matches.Count > room)
        {
            account.RulesPausedUntilUtc = DateTime.MaxValue;
            log.LogWarning("Rules paused for account {AccountId}: {Count} matches would pass the cap of {Cap} an hour",
                account.Id, matches.Count, options.HourlyCap);
            matches = matches.GetRange(0, room);
        }
        await db.SaveChangesAsync(ct);
        if (matches.Count == 0) return;

        var services = await db.ServiceDomains.AsNoTracking().ToDictionaryAsync(s => s.Domain, StringComparer.OrdinalIgnoreCase, ct);
        var planned = matches
            .Select(m => (m.Message, m.Rule, Path: Categories.LabelPath(m.Rule.Category, m.Message.FromDomain, m.Message.DmarcPass, services)))
            .ToList();
        var labelIds = new Dictionary<string, string>();
        foreach (var path in planned.Select(p => p.Path).Distinct())
            labelIds[path] = await mailbox.EnsureLabelAsync(path, ct);

        foreach (var byRule in planned.GroupBy(p => p.Rule.Id))
        {
            var rule = byRule.First().Rule;
            // Saved with the log row, so the label coming back through history reads as the tool's own change even when
            // the call timed out after Gmail applied it. The message stays New until Gmail answers, so a failed call is retried.
            foreach (var (message, _, path) in byRule)
            {
                var classification = Track(db, classifications.GetValueOrDefault(message.Id), message.Id, now);
                (classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.NoAi) =
                    (rule.Category, path, ClassificationSource.Rule, rule.Id, rule.NoAi);
                classifications[message.Id] = classification;
            }
            var changes = byRule.Select(p => Diff(p.Message, AddedBy(rule, p.Message, labelIds[p.Path]), RemovedBy(rule, p.Message))
                with { LabelPath = p.Path }).ToList();
            var refused = (await ApplyChangesAsync(db, account.Id, mailbox, changes, ActionReasons.Rule, rule.Id, now, ct)).ToHashSet();
            foreach (var (message, _, _) in byRule)
            {
                if (!refused.Contains(message))
                {
                    message.State = MessageState.Ruled;
                    continue;
                }
                message.State = MessageState.Skipped;
                Restore(db, classifications[message.Id], null);
                LogRefused(log, message, rule.Id);
            }
            await db.SaveChangesAsync(ct);
        }
    }

    // A forged sender could otherwise get its mail marked read or important by a rule meant for the real one (as D13 for labels).
    public static string[] AddedBy(Rule rule, Message message, string labelId) =>
        rule.MarkImportant && message.DmarcPass ? [labelId, Important] : [labelId];

    public static string[] RemovedBy(Rule rule, Message message) => rule.MarkRead && message.DmarcPass ? [Unread] : [];

    // D7 counts rules on new mail only; applying a preview is a deliberate act and never pauses them.
    private static async Task<HashSet<string>> RuledSinceAsync(TidyboxDb db, Account account, DateTime now, CancellationToken ct)
    {
        var hourAgo = now.AddHours(-1);
        var from = account.RulesPausedUntilUtc is { } resumedAt && resumedAt > hourAgo ? resumedAt : hourAgo;
        var batches = await db.ActionLogs
            .Where(l => l.AccountId == account.Id && l.Reason == ActionReasons.Rule && !l.Unconfirmed && l.ExecutedAtUtc > from)
            .Select(l => l.GmailIdsJson).ToListAsync(ct);
        return [.. batches.SelectMany(ids => JsonSerializer.Deserialize<string[]>(ids) ?? [])];
    }

    #endregion

    #region Nhãn Hub

    // User labels have ids like "Label_12"; system ones (INBOX, UNREAD) can never be a Hub category.
    internal static bool IsUserLabel(string id) => id.StartsWith("Label_", StringComparison.Ordinal);

    internal static string? HubLabelName(Message message, IReadOnlyDictionary<string, string>? labelNames) =>
        labelNames is null
            ? null
            : AccountSync.LabelsOf(message).Select(id => labelNames.GetValueOrDefault(id)).FirstOrDefault(name => Categories.Of(name) is not null);

    private static void LogRefused(ILogger log, Message message, int? ruleId) =>
        log.LogWarning("Gmail refused the label change for message {MessageId} (rule {RuleId}); left as it is", message.GmailId, ruleId);

    #endregion
}
