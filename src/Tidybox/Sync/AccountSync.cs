using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Google;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Sync;

public sealed record SyncSummary(int Changes, int Fetched, int Deleted, int Edited)
{
    public static readonly SyncSummary None = new(0, 0, 0, 0);
}

public static class AccountSync
{
    public static async Task<SyncSummary> RunAsync(
        TidyboxDb db, Account account, IMailbox mailbox, ClaudeLoginOptions claudeLogin, RuleOptions rules, bool recheckLabel,
        TimeProvider clock, ILogger log, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (recheckLabel)
        {
            var claudeLabelId = await LabelIdAsync(db, account.Id, mailbox, claudeLogin.LabelName, refresh: true, ct);
            await LabelStoredClaudeLoginAsync(db, account.Id, mailbox, claudeLogin, claudeLabelId, now, log, ct);
        }
        account.InboxUnread = await InboxUnreadOrLastAsync(account, mailbox, log, ct);

        if (account.HistoryId is not { } startHistoryId)
        {
            account.HistoryId = await mailbox.GetCurrentHistoryIdAsync(ct);
            account.LastSyncAtUtc = now;
            await db.SaveChangesAsync(ct);
            return SyncSummary.None;
        }

        HistoryPage page;
        try
        {
            page = await mailbox.ListHistorySinceAsync(startHistoryId, ct);
        }
        catch (HistoryExpiredException)
        {
            await RestartAfterGapAsync(db, account, mailbox, now, log, ct);
            return SyncSummary.None;
        }

        var (plan, edits) = await ApplyToKnownMessagesAsync(db, account.Id, page.Changes, ct);
        await RuleRunner.ConfirmPendingAsync(db, account.Id, ct);
        await RuleRunner.ApplyManualEditsAsync(db, account.Id, mailbox, edits, now, log, ct);
        var mustCheck = claudeLogin.Enabled && plan.ToFetch.Count > 0;
        var labelId = await LabelIdAsync(db, account.Id, mailbox, claudeLogin.LabelName, refresh: mustCheck && !recheckLabel, ct);
        foreach (var messageId in plan.ToFetch)
        {
            await StoreNewMessageAsync(db, account.Id, mailbox, messageId, claudeLogin, labelId, now, log, ct);
            // One by one, so a round that fails halfway keeps what it fetched instead of spending the quota again.
            await SaveUnlessStoredAsync(db, ct);
        }

        // Saved before the rules run: their pending work lives in Message.State, so a rule step that keeps failing
        // cannot hold the account's history back until it expires.
        account.HistoryId = page.LatestHistoryId;
        account.LastSyncAtUtc = now;
        await db.SaveChangesAsync(ct);

        await RuleRunner.ApplyRulesAsync(db, account, mailbox, rules, now, log, ct);
        // D15: what the AI was sure of while auto-label is on; AiWorker never calls Gmail itself.
        if (rules.Ai is { } ai)
            await AiApply.ApplyAsync(db, account.Id, mailbox, ai.AutoApplyMinConfidence, ai, rules.PaymentKeywords, now, log, ct, readyOnly: true);
        return new SyncSummary(page.Changes.Count, plan.ToFetch.Count, plan.Deleted.Count, edits.Count);
    }

    private static async Task<(HistoryPlan Plan, List<LabelEdit> Edits)> ApplyToKnownMessagesAsync(
        TidyboxDb db, string accountId, IReadOnlyList<HistoryChange> changes, CancellationToken ct)
    {
        var ids = changes.Select(c => c.MessageId).Distinct().ToList();
        // One JSON parameter: EF Core 10 otherwise sends one per id, and a bulk action in Gmail can pass SQLite's 32,766 limit.
        var known = await db.Messages.Where(m => m.AccountId == accountId && EF.Parameter(ids).Contains(m.GmailId)).ToListAsync(ct);
        var plan = HistoryApplier.Plan(changes, known.ToDictionary(m => m.GmailId, LabelsOf));
        var edits = new List<LabelEdit>();
        foreach (var message in known)
        {
            if (plan.Deleted.Contains(message.GmailId))
            {
                message.IsDeleted = true;
                continue;
            }
            if (!plan.NewLabels.TryGetValue(message.GmailId, out var labels)) continue;

            var before = LabelsOf(message);
            message.LabelIdsJson = JsonSerializer.Serialize(labels);
            var edit = new LabelEdit(message, [.. labels.Except(before)], [.. before.Except(labels)]);
            if (edit.Added.Count + edit.Removed.Count > 0) edits.Add(edit);
        }
        return (plan, edits);
    }

    private static async Task StoreNewMessageAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, string messageId, ClaudeLoginOptions claudeLogin, string labelId,
        DateTime now, ILogger log, CancellationToken ct)
    {
        MessageMeta? meta;
        try
        {
            meta = await mailbox.GetMetadataAsync(messageId, ct);
        }
        catch (GoogleApiException ex) when (FailsOnlyThisMessage(ex))
        {
            LogSkipped(log, messageId, ex);
            return;
        }
        if (meta is null) return;

        var message = ToMessage(accountId, messageId, meta);
        if (claudeLogin.Enabled && message.IsInbound)
        {
            try
            {
                await ApplyClaudeLoginRuleAsync(db, accountId, mailbox, messageId, meta, labelId, claudeLogin.FromDomain, now, log, ct);
            }
            catch (GoogleApiException ex) when (FailsOnlyThisMessage(ex))
            {
                LogSkipped(log, messageId, ex);
            }
        }
        // Added only once the rule has run: if its label change may not have landed, the next round fetches the message and runs it again.
        db.Messages.Add(message);
    }

    // A resort run may store the same message meanwhile (it does not take the account lock); it is in the database
    // either way, and the rest of the save, such as a Claude-Login log row, still goes in.
    private static async Task SaveUnlessStoredAsync(TidyboxDb db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            foreach (var added in db.ChangeTracker.Entries<Message>().Where(e => e.State == EntityState.Added).ToList())
                added.State = EntityState.Detached;
            await db.SaveChangesAsync(ct);
        }
    }

    private static void LogSkipped(ILogger log, string messageId, GoogleApiException ex) =>
        log.LogWarning("Skipping message {MessageId}: Gmail answered {Status} {Reason}",
            messageId, ex.HttpStatusCode, ex.Error?.Errors?.FirstOrDefault()?.Reason);

    internal static Message ToMessage(string accountId, string gmailId, MessageMeta meta)
    {
        var from = ParseAddress(Header(meta.Headers, "From"));
        var inbound = !meta.LabelIds.Contains("SENT");
        var claudeLogin = ClaudeLoginRule.SubjectMatches(meta.Headers);
        return new Message
        {
            AccountId = accountId,
            GmailId = gmailId,
            ThreadId = meta.ThreadId,
            FromAddress = from?.Address.ToLowerInvariant(),
            FromDomain = from?.Host.ToLowerInvariant(),
            Subject = Header(meta.Headers, "Subject"),
            ListId = Header(meta.Headers, "List-Id"),
            HasUnsubscribe = Header(meta.Headers, "List-Unsubscribe") is not null,
            InternalDateUtc = meta.InternalDateUtc,
            LabelIdsJson = JsonSerializer.Serialize(meta.LabelIds),
            IsInbound = inbound,
            // D4: rules never touch Claude-Login mail and its snippet (the sign-in link) is never stored; the AI sees sender and subject.
            State = MessageState.New,
            DmarcPass = DmarcPasses(meta.Headers),
            Snippet = inbound && !claudeLogin ? Snippets.Clean(meta.Snippet) : null,
        };
    }

    // Same test as the Claude-Login rule (D13): Gmail's own Authentication-Results, one dmarc=pass, for the From domain.
    private static bool DmarcPasses(IReadOnlyList<MessageHeader> headers)
    {
        var facts = ClaudeLoginRule.Inspect(headers);
        return string.Equals(facts.AuthServId, "mx.google.com", StringComparison.OrdinalIgnoreCase)
            && facts.DmarcResultCount == 1
            && string.Equals(facts.Dmarc, "pass", StringComparison.OrdinalIgnoreCase)
            && facts.FromDomain is not null
            && string.Equals(facts.DmarcHeaderFrom, facts.FromDomain, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Header(IReadOnlyList<MessageHeader> headers, string name) =>
        headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static MailAddress? ParseAddress(string? from)
    {
        if (string.IsNullOrWhiteSpace(from)) return null;
        if (MailAddress.TryCreate(from, out var address)) return address;
        // Display names MailAddress cannot parse (unquoted commas, encoded words) still wrap a usable <address>.
        var open = from.LastIndexOf('<');
        var close = from.LastIndexOf('>');
        return open >= 0 && close > open && MailAddress.TryCreate(from[(open + 1)..close], out address) ? address : null;
    }

    internal static IReadOnlyList<string> LabelsOf(Message message) =>
        JsonSerializer.Deserialize<string[]>(message.LabelIdsJson) ?? [];

    private static async Task<string> LabelIdAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, string labelName, bool refresh, CancellationToken ct)
    {
        var row = await db.GmailLabels.FindAsync([accountId, labelName], ct);
        if (row is not null && !refresh) return row.GmailLabelId;

        // Resolved again before every write, so a label deleted in Gmail gets recreated instead of failing every round.
        var labelId = await mailbox.EnsureLabelAsync(labelName, ct);
        if (row is null)
            db.GmailLabels.Add(new GmailLabel { AccountId = accountId, Name = labelName, GmailLabelId = labelId });
        else
            row.GmailLabelId = labelId;
        return labelId;
    }

    // Mail stored before the rule knew its subject: the stored DMARC result is the same test (D13) the live headers get.
    // Once per start, and a refused change only logs a warning, so it can never hold the sync round back.
    private static async Task LabelStoredClaudeLoginAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, ClaudeLoginOptions options, string labelId, DateTime now, ILogger log, CancellationToken ct)
    {
        if (!options.Enabled) return;
        var domain = options.FromDomain!.Trim().ToLowerInvariant();
        var stored = await db.Messages
            .Where(m => m.AccountId == accountId && m.IsInbound && !m.IsDeleted && m.DmarcPass && m.FromDomain == domain
                && m.Subject != null && m.Subject.StartsWith(ClaudeLoginRule.Subject))
            .ToListAsync(ct);
        var todo = stored.Where(m => ClaudeLoginRule.SubjectMatches(m.Subject) && !LabelsOf(m).Contains(labelId)).ToList();
        if (todo.Count == 0) return;

        var ids = todo.Select(m => m.GmailId).ToList();
        var entry = new ActionLog
        {
            AccountId = accountId,
            GmailIdsJson = JsonSerializer.Serialize(ids),
            InverseJson = JsonSerializer.Serialize(new { addLabelIds = Array.Empty<string>(), removeLabelIds = new[] { labelId } }),
            Reason = "claude-login-verified",
            ExecutedAtUtc = now,
        };
        db.ActionLogs.Add(entry);
        await db.SaveChangesAsync(ct);
        try
        {
            foreach (var chunk in ids.Chunk(1000))
                await mailbox.BatchModifyAsync(chunk, [labelId], [], ct);
        }
        catch (GoogleApiException ex) when ((int)ex.HttpStatusCode is >= 400 and < 500)
        {
            db.ActionLogs.Remove(entry);
            await db.SaveChangesAsync(CancellationToken.None);
            log.LogWarning("Gmail refused the Claude-Login label on {Count} stored messages: {Status}", ids.Count, ex.HttpStatusCode);
            return;
        }
        foreach (var message in todo) message.LabelIdsJson = JsonSerializer.Serialize(LabelsOf(message).Append(labelId));
        await db.SaveChangesAsync(ct);
        log.LogInformation("Claude-Login rule: labelled {Count} stored messages", ids.Count);
    }

    private static async Task ApplyClaudeLoginRuleAsync(
        TidyboxDb db, string accountId, IMailbox mailbox, string messageId, MessageMeta message, string labelId, string? domain,
        DateTime now, ILogger log, CancellationToken ct)
    {
        var verdict = ClaudeLoginRule.Check(message.Headers, domain);
        var change = ClaudeLoginRule.ChangeFor(verdict, message.LabelIds.Contains(labelId));
        if (verdict != ClaudeLoginVerdict.NotMatched)
            log.LogInformation("Claude-Login rule: message {MessageId} {Verdict}, label {Change}", messageId, verdict, change);
        if (change == LabelChange.None) return;

        var add = change == LabelChange.Add ? labelId : null;
        var remove = change == LabelChange.Remove ? labelId : null;
        var entry = new ActionLog
        {
            AccountId = accountId,
            GmailIdsJson = JsonSerializer.Serialize(new[] { messageId }),
            InverseJson = JsonSerializer.Serialize(new { addLabelIds = Ids(remove), removeLabelIds = Ids(add) }),
            Reason = verdict == ClaudeLoginVerdict.Verified ? "claude-login-verified" : "claude-login-unverified",
            ExecutedAtUtc = now,
        };
        // Log first: once Gmail has the label right, the next round sees nothing to do and would never log it.
        db.ActionLogs.Add(entry);
        await db.SaveChangesAsync(ct);
        try
        {
            await mailbox.ModifyLabelsAsync(messageId, add, remove, ct);
        }
        // Only a 4xx proves Gmail refused. After a timeout or reset the change may have landed, so the row stays;
        // undoing a change that never landed does nothing.
        catch (GoogleApiException ex) when ((int)ex.HttpStatusCode is >= 400 and < 500)
        {
            db.ActionLogs.Remove(entry);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    // The count is only shown on the overview, so a Gmail hiccup here keeps the last one instead of costing the round.
    // 401, 403 and 429 still fail the round: they concern the whole account or its quota.
    private static async Task<int?> InboxUnreadOrLastAsync(Account account, IMailbox mailbox, ILogger log, CancellationToken ct)
    {
        try
        {
            return await mailbox.GetInboxUnreadAsync(ct);
        }
        catch (Exception ex) when (ex switch
        {
            GoogleApiException g => g.HttpStatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound || (int)g.HttpStatusCode >= 500,
            HttpRequestException => true,
            TaskCanceledException => !ct.IsCancellationRequested,
            _ => false,
        })
        {
            var reason = ex is GoogleApiException api ? $"{(int)api.HttpStatusCode} {api.Error?.Message ?? api.HttpStatusCode.ToString()}" : ex.GetType().Name;
            log.LogWarning("Inbox unread count for account {AccountId} kept at {Count}: Gmail answered {Reason}", account.Id, account.InboxUnread, reason);
            return account.InboxUnread;
        }
    }

    // 401, 403 and 429 concern the whole account or its quota, so the round is retried instead.
    internal static bool FailsOnlyThisMessage(GoogleApiException ex) =>
        ex.HttpStatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound;

    private static async Task RestartAfterGapAsync(TidyboxDb db, Account account, IMailbox mailbox, DateTime now, ILogger log, CancellationToken ct)
    {
        // Nothing clears a gap yet, so widen an earlier one instead of losing its start.
        account.GapFromUtc ??= account.LastSyncAtUtc ?? account.ConnectedAtUtc;
        account.GapToUtc = now;
        account.HistoryId = await mailbox.GetCurrentHistoryIdAsync(ct);
        account.LastSyncAtUtc = now;
        await db.SaveChangesAsync(ct);
        log.LogWarning("Gmail history expired for account {AccountId}; gap recorded", account.Id);
    }

    private static string[] Ids(string? id) => id is null ? [] : [id];
}
