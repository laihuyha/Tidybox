using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

public sealed record PreviewSample(string AccountId, DateTime? ReceivedUtc, string? From, string? Subject, string? CurrentCategory);

public sealed record PreviewResult(
    Guid Id, int Total, IReadOnlyDictionary<string, int> ByAccount, IReadOnlyList<PreviewSample> Samples, DateTime ExpiresAtUtc);

public sealed record ApplyOutcome(int Applied, int Skipped);

// B4: a rule run over mail already stored. Applying takes the preview's id, so what is applied is what was shown,
// less any message that changed since.
public static class RulePreview
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private const int SampleSize = 20;

    // ponytail: scans every stored message in memory; fine for a personal mailbox, page it if previews get slow.
    public static async Task<PreviewResult> CreateAsync(TidyboxDb db, Rule rule, RuleOptions options, DateTime now, CancellationToken ct)
    {
        var fits = await CheckerAsync(db, rule, options, ct);
        var stored = await db.Messages.AsNoTracking().Where(m => m.IsInbound && !m.IsDeleted && m.State != MessageState.New).ToListAsync(ct);
        var classifications = await db.Classifications.AsNoTracking().ToDictionaryAsync(c => c.MessageId, ct);
        var matched = stored.Where(m => fits(m, classifications.GetValueOrDefault(m.Id))).OrderByDescending(m => m.InternalDateUtc).ToList();

        await db.Previews.Where(p => p.ExpiresAtUtc <= now).ExecuteDeleteAsync(ct);
        var preview = new Preview
        {
            Id = Guid.NewGuid(),
            RuleId = rule.Id,
            MessageIdsJson = JsonSerializer.Serialize(matched.Select(m => m.Id)),
            CreatedAtUtc = now,
            ExpiresAtUtc = now + Lifetime,
        };
        db.Previews.Add(preview);
        await db.SaveChangesAsync(ct);

        var samples = matched.Take(SampleSize)
            .Select(m => new PreviewSample(m.AccountId, m.InternalDateUtc, m.FromAddress, m.Subject, classifications.GetValueOrDefault(m.Id)?.Category));
        return new PreviewResult(
            preview.Id, matched.Count, matched.GroupBy(m => m.AccountId).ToDictionary(g => g.Key, g => g.Count()), [.. samples], preview.ExpiresAtUtc);
    }

    public static async Task<IReadOnlyList<string>> AccountsOfAsync(TidyboxDb db, Preview preview, CancellationToken ct)
    {
        var ids = IdsOf(preview);
        return await db.Messages.Where(m => EF.Parameter(ids).Contains(m.Id)).Select(m => m.AccountId).Distinct().ToListAsync(ct);
    }

    public static async Task<ApplyOutcome> ApplyAsync(
        TidyboxDb db, long[] ids, Rule rule, string accountId, IMailbox mailbox, RuleOptions options, DateTime now, ILogger log,
        CancellationToken ct)
    {
        var messages = await db.Messages.Where(m => m.AccountId == accountId && EF.Parameter(ids).Contains(m.Id)).ToListAsync(ct);
        var messageIds = messages.Select(m => m.Id).ToList();
        var classifications = await db.Classifications
            .Where(c => EF.Parameter(messageIds).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);
        // Checked again: mail deleted, moved by hand or filed elsewhere since the preview stays as it is now.
        var fits = await CheckerAsync(db, rule, options, ct);
        var eligible = messages.Where(m => fits(m, classifications.GetValueOrDefault(m.Id))).ToList();
        // Filed by this rule already, by an earlier apply of this preview that failed on another account: not "changed since".
        var alreadyFiled = messages.Count(m => classifications.GetValueOrDefault(m.Id) is { Source: ClassificationSource.Rule } c && c.RuleId == rule.Id);
        var changedSince = messages.Count - eligible.Count - alreadyFiled;
        if (eligible.Count == 0) return new ApplyOutcome(0, changedSince);

        var hub = await HubFiling.LoadAsync(db, mailbox, eligible.Any(m => AccountSync.LabelsOf(m).Any(RuleRunner.IsUserLabel)), ct);
        var work = new List<(MessageLabelChange, Classification, ClassificationBefore?)>();
        foreach (var message in eligible)
        {
            var path = hub.PathOf(rule.Category, message);
            var labelId = await hub.LabelIdAsync(path, ct);
            var previousHub = hub.PreviousHub(message, labelId);

            var classification = classifications.GetValueOrDefault(message.Id);
            var before = ClassificationBefore.Of(classification);
            classification = RuleRunner.Track(db, classification, message.Id, now);
            (classification.Category, classification.LabelPath, classification.Source, classification.RuleId, classification.NoAi) =
                (rule.Category, path, ClassificationSource.Rule, rule.Id, rule.NoAi);

            var add = RuleRunner.AddedBy(rule, message, labelId);
            var remove = RuleRunner.RemovedBy(rule, message).Concat(previousHub);
            work.Add((RuleRunner.Diff(message, add, remove) with { LabelPath = path, Before = before }, classification, before));
        }

        var refused = (await RuleRunner.ApplyOrRestoreAsync(db, accountId, mailbox, work, ActionReasons.Preview, rule.Id, now, ct)).ToHashSet();
        foreach (var message in eligible)
        {
            if (!refused.Contains(message))
            {
                message.State = MessageState.Ruled;
                continue;
            }
            log.LogWarning("Gmail refused the label change for message {MessageId} (preview of rule {RuleId}); left as it is", message.GmailId, rule.Id);
        }
        await db.SaveChangesAsync(ct);
        return new ApplyOutcome(eligible.Count - refused.Count, changedSince + refused.Count);
    }

    public static long[] IdsOf(Preview preview) => JsonSerializer.Deserialize<long[]>(preview.MessageIdsJson) ?? [];

    // What a label change may touch: never mail the user filed by hand, sent mail, spam or trash.
    internal static bool Eligible(Message message, Classification? classification) =>
        message.IsInbound && !message.IsDeleted && message.State != MessageState.New
        && classification?.Source != ClassificationSource.User
        && !AccountSync.LabelsOf(message).Any(RuleRunner.NotForRules.Contains);

    // Rules also leave Claude-Login mail alone (D4); the AI may still file it.
    internal static bool ForRules(Message message, Classification? classification) =>
        Eligible(message, classification) && !ClaudeLoginRule.SubjectMatches(message.Subject);

    // Eligible mail the rule matches and that is not in its category yet; never payment mail for a junk rule (D11).
    private static async Task<Func<Message, Classification?, bool>> CheckerAsync(
        TidyboxDb db, Rule rule, RuleOptions options, CancellationToken ct)
    {
        var compiled = CompiledRule.From(rule);
        var paymentRules = rule.Category != Categories.Junk
            ? []
            : (await db.Rules.AsNoTracking().Where(r => r.Enabled && Categories.Payment.Contains(r.Category)).ToListAsync(ct))
                .Select(CompiledRule.From).ToList();

        return (message, classification) =>
        {
            if (!ForRules(message, classification) || classification?.Category == rule.Category) return false;

            var facts = MailFacts.Of(message, classification?.Category);
            if (!compiled.Matches(facts)) return false;
            return rule.Category != Categories.Junk
                || !(RuleEngine.IsPayment(facts, options.PaymentKeywords) || paymentRules.Any(r => r.Matches(facts)));
        };
    }
}
