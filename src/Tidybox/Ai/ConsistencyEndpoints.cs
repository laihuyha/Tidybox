using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Ai;

// One kind of mail in one group (SameKind), senders split across groups, and Hub labels left empty.
public static class ConsistencyEndpoints
{
    private const int MaxSenderLength = 320, MaxRuleName = 100;

    public sealed record SenderInput(string? Sender, string? Category);

    public static void MapConsistencyEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/consistency").AddEndpointFilter<Tidybox.Logging.UserActionFilter>();
        api.MapGet("/", StatusAsync);
        api.MapPost("/settle", SettleAsync);
        api.MapPost("/senders/keep", KeepSplitAsync);
        api.MapPost("/senders/file", FileSenderAsync);
        api.MapGet("/labels", (IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, CancellationToken ct) =>
            EmptyLabelsAsync(false, dbFactory, auth, quotas, ct));
        api.MapPost("/labels/prune", (IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, CancellationToken ct) =>
            EmptyLabelsAsync(true, dbFactory, auth, quotas, ct));
    }

    private static async Task<IResult> StatusAsync(IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var filed = await SameKind.FiledAsync(db, null, ct);
        var moves = SameKind.Plan(filed);
        var kept = (await db.AppFlags.AsNoTracking().Where(f => f.Key.StartsWith(SameKind.KeptFlag)).Select(f => f.Key).ToListAsync(ct))
            .Select(k => k[SameKind.KeptFlag.Length..]).ToHashSet();
        return Results.Ok(new
        {
            moves = moves.Count,
            pairs = moves.GroupBy(m => (m.From, m.To)).Select(g => new { from = g.Key.From, to = g.Key.To, count = g.Count() }).OrderByDescending(p => p.count),
            suggestions = await SameKind.SuggestAsync(db, save: false, clock.GetUtcNow().UtcDateTime, ct),
            senders = SameKind.Split(filed, kept).Select(s => new
            {
                sender = s.Sender, total = s.Total, byAi = s.ByAi, groups = s.Groups.Select(g => new { category = g.Category, count = g.Count }),
            }),
        });
    }

    private static async Task<IResult> SettleAsync(
        IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var log = loggers.CreateLogger(typeof(SameKind));
        IReadOnlyList<SameKindMove> moves;
        int suggested;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            suggested = await SameKind.SuggestAsync(db, save: true, now, ct);
            moves = SameKind.Plan(await SameKind.FiledAsync(db, null, ct));
        }

        var (moved, skipped, failed) = await PerAccount.ApplyAsync(moves.Select(m => m.AccountId).Distinct(), accountId =>
            AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (db, _, gmail) =>
            {
                var mailbox = quotas.Mailbox(gmail, accountId);
                var (outcome, removed) = await SameKind.MoveAsync(db, accountId, mailbox, moves, now, log, ct);
                await LabelPrune.AfterAsync(mailbox, removed, log, ct);
                return Results.Ok(outcome);
            }), log, ct);
        return Results.Ok(new { moved, skipped, suggested, failed });
    }

    private static async Task<IResult> KeepSplitAsync(SenderInput input, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        if (SenderOf(input.Sender) is not { } sender) return Bad("Thiếu địa chỉ người gửi.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var key = SameKind.KeptFlag + sender;
        if (await db.AppFlags.AnyAsync(f => f.Key == key, ct)) return Results.NoContent();
        db.AppFlags.Add(new AppFlag { Key = key });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    // A rule for the sender, last in order like any new rule, then applied to the sender's stored mail that it would take
    // as new mail: mail an earlier rule files (security alerts) and mail filed by hand stay where they are.
    private static async Task<IResult> FileSenderAsync(
        SenderInput input, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, IConfiguration config, TimeProvider clock,
        ILoggerFactory loggers, CancellationToken ct)
    {
        if (SenderOf(input.Sender) is not { } sender) return Bad("Thiếu địa chỉ người gửi.");
        if (input.Category is not { } category || !Categories.IsKnown(category)) return Bad("Nhóm không hợp lệ.");
        var now = clock.GetUtcNow().UtcDateTime;
        var options = RuleOptions.FromConfig(config);
        var log = loggers.CreateLogger(typeof(RulePreview));

        Rule rule;
        Dictionary<string, long[]> byAccount;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var name = $"Người gửi {sender}";
            rule = new Rule { Name = name.Length > MaxRuleName ? name[..MaxRuleName] : name, Enabled = true, FromPattern = sender, Category = category };
            rule.Priority = (await db.Rules.MaxAsync(r => (int?)r.Priority, ct) ?? -1) + 1;
            db.Rules.Add(rule);
            await db.SaveChangesAsync(ct);

            var rules = await CompiledRule.LoadEnabledAsync(db, ct);
            var mail = await db.Messages.AsNoTracking().Where(m => m.FromAddress == sender && m.IsInbound && !m.IsDeleted).ToListAsync(ct);
            var ids = mail.Select(m => m.Id).ToList();
            var current = await db.Classifications.AsNoTracking().Where(c => EF.Parameter(ids).Contains(c.MessageId))
                .ToDictionaryAsync(c => c.MessageId, c => c.Category, ct);
            byAccount = mail
                .Where(m => RuleEngine.FirstMatch(rules, MailFacts.Of(m, current.GetValueOrDefault(m.Id)), options.PaymentKeywords)?.Rule.Id == rule.Id)
                .GroupBy(m => m.AccountId).ToDictionary(g => g.Key, g => g.Select(m => m.Id).ToArray());
        }

        var (applied, skipped, failed) = await PerAccount.ApplyAsync(byAccount.Keys, accountId =>
            AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (db, _, gmail) =>
            {
                var mailbox = quotas.Mailbox(gmail, accountId);
                var outcome = await RulePreview.ApplyAsync(db, byAccount[accountId], rule, accountId, mailbox, options, now, log, ct);
                await LabelPrune.AfterAsync(mailbox, null, log, ct);
                return Results.Ok(outcome);
            }), log, ct);
        return Results.Ok(new { ruleId = rule.Id, applied, skipped, failed });
    }

    private static async Task<IResult> EmptyLabelsAsync(
        bool delete, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, CancellationToken ct)
    {
        List<string> accountIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            accountIds = await db.Accounts.AsNoTracking().Select(a => a.Id).ToListAsync(ct);

        var accounts = new List<object>();
        var failed = new List<object>();
        foreach (var accountId in accountIds)
        {
            var result = await AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (_, _, gmail) =>
                Results.Ok(await LabelPrune.EmptyAsync(quotas.Mailbox(gmail, accountId), delete, null, ct)));
            if (result is Ok<IReadOnlyList<string>> { Value: { } labels })
            {
                accounts.Add(new { accountId, labels });
                continue;
            }
            failed.Add(new AccountFailure(accountId, PerAccount.ReasonOf(result)));
        }
        return Results.Ok(new { accounts, failed });
    }

    private static string? SenderOf(string? text) =>
        text?.Trim().ToLowerInvariant() is { Length: > 2 and <= MaxSenderLength } sender && sender.Contains('@') && !sender.Contains('*') ? sender : null;

    private static IResult Bad(string detail) => Results.Problem(detail, statusCode: StatusCodes.Status400BadRequest);
}
