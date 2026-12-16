using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Data;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Actions;

public static class ActionEndpoints
{
    private const int MaxRows = 500;
    private static readonly string[] Shown =
        [ActionReasons.Rule, ActionReasons.Preview, ActionReasons.Ai, ActionReasons.Review, ActionReasons.SameKind, ActionReasons.Service, ActionReasons.UserMoved, ActionReasons.Undo];

    public static void MapActionEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/actions").AddEndpointFilter<Tidybox.Logging.UserActionFilter>();
        api.MapGet("/", ListAsync);
        api.MapPost("/{id:long}/undo", UndoAsync);
    }

    private static async Task<IResult> ListAsync(IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now - ActionUndo.Window;
        var rows = await db.ActionLogs.AsNoTracking()
            .Where(l => l.ExecutedAtUtc > since && Shown.Contains(l.Reason))
            .OrderByDescending(l => l.Id).Take(MaxRows).ToListAsync(ct);
        var ruleNames = await db.Rules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        return Results.Ok(rows.Select(l =>
        {
            var inverse = LabelInverse.Of(l);
            return new
            {
                l.Id, l.AccountId, l.Reason, l.RuleId, RuleName = l.RuleId is { } id ? ruleNames.GetValueOrDefault(id) : null, l.LabelPath,
                Count = (JsonSerializer.Deserialize<string[]>(l.GmailIdsJson) ?? []).Length,
                Added = inverse.RemoveLabelIds, Removed = inverse.AddLabelIds,
                l.ExecutedAtUtc, l.UndoneAtUtc, l.Unconfirmed, CanUndo = ActionUndo.CanUndo(l, now),
            };
        }));
    }

    private static async Task<IResult> UndoAsync(
        long id, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, TimeProvider clock, ILoggerFactory loggers,
        CancellationToken ct)
    {
        string accountId;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var found = await db.ActionLogs.AsNoTracking().Where(l => l.Id == id).Select(l => l.AccountId).FirstOrDefaultAsync(ct);
            if (found is null) return Results.Problem("Không còn thao tác này.", statusCode: StatusCodes.Status404NotFound);
            accountId = found;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        return await AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (db, _, gmail) =>
        {
            var entry = await db.ActionLogs.SingleAsync(l => l.Id == id, ct);
            if (!ActionUndo.CanUndo(entry, now))
                return Results.Problem(entry.UndoneAtUtc is null ? "Thao tác này không hoàn tác được nữa." : "Thao tác này đã được hoàn tác.",
                    statusCode: StatusCodes.Status409Conflict);
            var mailbox = quotas.Mailbox(gmail, accountId);
            var outcome = await ActionUndo.UndoAsync(db, entry, mailbox, now, ct);
            await LabelPrune.AfterAsync(mailbox, LabelInverse.Of(entry).RemoveLabelIds, loggers.CreateLogger(typeof(LabelPrune)), ct);
            return Results.Ok(outcome);
        });
    }
}
