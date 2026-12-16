using System.Net;
using System.Text.Json;
using Google;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Resort;

public sealed record RuleMatches(int RuleId, long[] MessageIds);

// H1: stores an account's mail from a date range, then runs the enabled rules over it as one preview to apply.
public static class Resorter
{
    public static string QueryFor(ResortJob job)
    {
        // after: may leave out the exact second; one second early is harmless since each message's date is checked again.
        var after = job.FromUtc is { } from ? $"after:{Seconds(from) - 1} " : "";
        // Sent mail and drafts never go through rules; messages.list leaves out spam and trash on its own.
        return $"{after}before:{Seconds(job.ToUtc) + 1} -in:sent -in:draft";
    }

    // State is a concurrency token: once the job is cancelled, the next save fails and the job stops where it is.
    public static async Task RunAsync(
        TidyboxDb db, ResortJob job, IMailbox mailbox, RuleOptions options, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        try
        {
            await ScanAsync(db, job, mailbox, clock, log, ct);
            var matches = await MatchAsync(db, job, options, ct);
            job.MatchesJson = JsonSerializer.Serialize(matches);
            (job.State, job.FinishedAtUtc, job.Error) = (ResortState.Done, clock.GetUtcNow().UtcDateTime, null);
            if (matches.Count == 0) await ClearCoveredGapAsync(db, job, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            log.LogInformation("Resort job {JobId} stopped: cancelled", job.Id);
        }
    }

    private static async Task ScanAsync(TidyboxDb db, ResortJob job, IMailbox mailbox, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        job.State = ResortState.Running;
        var labelNames = new Dictionary<string, string>(await mailbox.ListLabelsAsync(ct));
        // Pages all read before a restart: only the matching is left.
        var listed = job.Scanned > 0 && job.PageToken is null;
        while (!listed)
        {
            MessageIdPage page;
            try
            {
                page = await mailbox.ListMessageIdsAsync(QueryFor(job), job.PageToken, ct);
            }
            // A page token kept across a long stop may be refused; listing again costs little since stored mail is not fetched.
            catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.BadRequest && job.PageToken is not null)
            {
                (job.PageToken, job.Scanned) = (null, 0);
                continue;
            }

            var ids = page.Ids.ToList();
            var known = (await db.Messages.Where(m => m.AccountId == job.AccountId && EF.Parameter(ids).Contains(m.GmailId))
                .Select(m => m.GmailId).ToListAsync(ct)).ToHashSet();
            foreach (var id in ids.Where(id => !known.Contains(id)))
                await ImportAsync(db, job, mailbox, id, labelNames, clock.GetUtcNow().UtcDateTime, log, ct);

            (job.Scanned, job.PageToken, job.Error) = (job.Scanned + ids.Count, page.NextPageToken, null);
            await db.SaveChangesAsync(ct);
            listed = page.NextPageToken is null;
        }
    }

    public static async Task<ApplyOutcome> ApplyAsync(
        TidyboxDb db, ResortJob job, IMailbox mailbox, RuleOptions options, DateTime now, ILogger log, CancellationToken ct)
    {
        // Matched again: mail that a rule added, reordered or edited since the scan now files elsewhere is left out.
        var ruleNow = (await MatchAsync(db, job, options, ct))
            .SelectMany(m => m.MessageIds.Select(id => (Id: id, m.RuleId))).ToDictionary(p => p.Id, p => p.RuleId);
        var (applied, skipped) = (0, 0);
        foreach (var match in MatchesOf(job))
        {
            var rule = await db.Rules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == match.RuleId, ct);
            var ids = rule is { Enabled: true }
                ? match.MessageIds.Where(id => ruleNow.GetValueOrDefault(id, rule.Id) == rule.Id).ToArray()
                : [];
            skipped += match.MessageIds.Length - ids.Length;
            if (ids.Length == 0) continue;

            var outcome = await RulePreview.ApplyAsync(db, ids, rule!, job.AccountId, mailbox, options, now, log, ct);
            (applied, skipped) = (applied + outcome.Applied, skipped + outcome.Skipped);
        }

        job.AppliedAtUtc = now;
        await ClearCoveredGapAsync(db, job, ct);
        await db.SaveChangesAsync(ct);
        return new ApplyOutcome(applied, skipped);
    }

    public static IReadOnlyList<RuleMatches> MatchesOf(ResortJob job) =>
        job.MatchesJson is null ? [] : JsonSerializer.Deserialize<RuleMatches[]>(job.MatchesJson) ?? [];

    // D2 over the stored mail in the range: each message goes to its first matching rule, unless already in that category.
    internal static async Task<List<RuleMatches>> MatchAsync(TidyboxDb db, ResortJob job, RuleOptions options, CancellationToken ct)
    {
        var rules = await CompiledRule.LoadEnabledAsync(db, ct);
        var (accountId, from, to) = (job.AccountId, job.FromUtc, job.ToUtc);
        var messages = await db.Messages.AsNoTracking()
            .Where(m => m.AccountId == accountId && m.InternalDateUtc < to && (from == null || m.InternalDateUtc >= from))
            .OrderByDescending(m => m.InternalDateUtc).ToListAsync(ct);
        var ids = messages.Select(m => m.Id).ToList();
        var classifications = await db.Classifications.AsNoTracking()
            .Where(c => EF.Parameter(ids).Contains(c.MessageId)).ToDictionaryAsync(c => c.MessageId, ct);

        var byRule = new Dictionary<int, List<long>>();
        foreach (var message in messages)
        {
            var classification = classifications.GetValueOrDefault(message.Id);
            if (!RulePreview.ForRules(message, classification)) continue;
            var rule = RuleEngine.FirstMatch(rules, MailFacts.Of(message, classification?.Category), options.PaymentKeywords)?.Rule;
            if (rule is null || classification?.Category == rule.Category) continue;
            if (!byRule.TryGetValue(rule.Id, out var list)) byRule[rule.Id] = list = [];
            list.Add(message.Id);
        }
        return [.. rules.Where(r => byRule.ContainsKey(r.Rule.Id)).Select(r => new RuleMatches(r.Rule.Id, [.. byRule[r.Rule.Id]]))];
    }

    private static async Task ImportAsync(
        TidyboxDb db, ResortJob job, IMailbox mailbox, string gmailId, Dictionary<string, string> labelNames, DateTime now,
        ILogger log, CancellationToken ct)
    {
        MessageMeta? meta;
        try
        {
            meta = await mailbox.GetMetadataAsync(gmailId, ct);
        }
        catch (GoogleApiException ex) when (AccountSync.FailsOnlyThisMessage(ex))
        {
            log.LogWarning("Resort skipped message {MessageId}: Gmail answered {Status}", gmailId, ex.HttpStatusCode);
            return;
        }
        // Mail past the range end belongs to the sync round, which may not have stored it yet.
        if (meta is not { InternalDateUtc: { } date } || meta.LabelIds.Contains("DRAFT") || date >= job.ToUtc || date < job.FromUtc) return;

        var message = AccountSync.ToMessage(job.AccountId, gmailId, meta);
        // Old mail waits for this job's preview: the rules on new mail only take New.
        if (message.State == MessageState.New) message.State = MessageState.NoMatch;
        if (message.IsInbound && AccountSync.LabelsOf(message).Any(id => RuleRunner.IsUserLabel(id) && !labelNames.ContainsKey(id)))
            foreach (var (id, name) in await mailbox.ListLabelsAsync(ct)) labelNames[id] = name;
        var filed = message.IsInbound ? RuleRunner.HubLabelName(message, labelNames) : null;
        if (filed is not null) message.State = MessageState.Skipped;

        // One transaction: a message saved without its classification would be open to the rules on the next run.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Messages.Add(message);
        // Counted in the same save as the message, so a stop never leaves stored mail uncounted.
        job.Imported++;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        // The sync round stored the same message meanwhile; it is in the database either way.
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            db.Entry(message).State = EntityState.Detached;
            job.Imported--;
            return;
        }

        Classification? classification = null;
        if (filed is not null)
        {
            // Old mail already under a Hub category was filed by the user, or by Tidybox before: it keeps that choice.
            classification = new Classification
            {
                MessageId = message.Id, Category = Categories.Of(filed), LabelPath = filed, Source = ClassificationSource.User, UpdatedAtUtc = now,
            };
            db.Classifications.Add(classification);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        // Not kept tracked: over a whole mailbox every save would scan them all again.
        db.Entry(message).State = EntityState.Detached;
        if (classification is not null) db.Entry(classification).State = EntityState.Detached;
    }

    private static async Task ClearCoveredGapAsync(TidyboxDb db, ResortJob job, CancellationToken ct)
    {
        var account = await db.Accounts.FindAsync([job.AccountId], ct);
        if (account is null) return;
        // Read again: the sync round may have recorded a newer gap since this job loaded the account.
        await db.Entry(account).ReloadAsync(ct);
        if (account is { GapFromUtc: { } gapFrom, GapToUtc: { } gapTo } && (job.FromUtc is null || job.FromUtc <= gapFrom) && job.ToUtc >= gapTo)
            (account.GapFromUtc, account.GapToUtc) = (null, null);
    }

    private static long Seconds(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
