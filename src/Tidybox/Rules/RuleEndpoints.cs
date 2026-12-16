using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

public sealed record RuleInput(
    string Name, bool Enabled, string[]? AccountIds, Combinator Combinator, string? FromPattern, string? DomainPattern,
    string? SubjectContains, string? SubjectRegex, string? ListIdPattern, bool? HasUnsubscribe, string Category,
    bool MarkRead, bool MarkImportant, bool NoAi);

public sealed record RuleOrder(int[] Ids);

public static partial class RuleEndpoints
{
    private const int MaxListLength = 2000, MaxRegexLength = 200, MaxNameLength = 100, MaxServiceNameLength = 50;

    public static void MapRuleEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter<Tidybox.Logging.UserActionFilter>();
        api.MapGet("/categories", () => Categories.All);
        api.MapGet("/rules", ListRulesAsync);
        api.MapPost("/rules", CreateRuleAsync);
        api.MapPut("/rules/{id:int}", UpdateRuleAsync);
        api.MapDelete("/rules/{id:int}", DeleteRuleAsync);
        api.MapPost("/rules/order", ReorderRulesAsync);
        api.MapGet("/rules/suggestions", async (IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct) =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return Results.Ok(await RuleSuggestions.ListAsync(db, ct));
        });
        api.MapPost("/rules/{id:int}/preview", PreviewRuleAsync);
        api.MapPost("/previews/{id:guid}/apply", ApplyPreviewAsync);
        api.MapGet("/services", ListServicesAsync);
        api.MapPost("/services", AddServiceAsync);
        api.MapPut("/services/{domain}", UpdateServiceAsync);
        api.MapDelete("/services/{domain}", DeleteServiceAsync);
        api.MapPost("/services/{domain}/relabel", RelabelServiceAsync);
        api.MapPost("/accounts/{id}/resume-rules", ResumeRulesAsync);
    }

    private static async Task<IResult> ListRulesAsync(IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rules = await db.Rules.AsNoTracking().OrderBy(r => r.Priority).ThenBy(r => r.Id).ToListAsync(ct);
        return Results.Ok(rules.Select(ToView));
    }

    private static async Task<IResult> CreateRuleAsync(RuleInput input, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = new Rule { Name = "", Category = "" };
        if (await ApplyAsync(db, rule, input, ct) is { } problem) return problem;

        rule.Priority = (await db.Rules.MaxAsync(r => (int?)r.Priority, ct) ?? -1) + 1;
        db.Rules.Add(rule);
        await db.SaveChangesAsync(ct);
        return Results.Ok(ToView(rule));
    }

    private static async Task<IResult> UpdateRuleAsync(int id, RuleInput input, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.Rules.FindAsync([id], ct);
        if (rule is null) return NotFound("Không còn luật này.");
        if (await ApplyAsync(db, rule, input, ct) is { } problem) return problem;

        await db.SaveChangesAsync(ct);
        return Results.Ok(ToView(rule));
    }

    private static async Task<IResult> DeleteRuleAsync(int id, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var deleted = await db.Rules.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        return deleted == 0 ? NotFound("Không còn luật này.") : Results.NoContent();
    }

    private static async Task<IResult> ReorderRulesAsync(RuleOrder order, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rules = await db.Rules.ToDictionaryAsync(r => r.Id, ct);
        if (order.Ids is null || order.Ids.Length != rules.Count || !order.Ids.Order().SequenceEqual(rules.Keys.Order()))
            return BadRequest("Danh sách luật đã đổi, tải lại trang rồi sắp xếp lại.");

        for (var i = 0; i < order.Ids.Length; i++)
            rules[order.Ids[i]].Priority = i;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> PreviewRuleAsync(
        int id, IDbContextFactory<TidyboxDb> dbFactory, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rule = await db.Rules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return NotFound("Không còn luật này.");
        return Results.Ok(await RulePreview.CreateAsync(db, rule, RuleOptions.FromConfig(config), clock.GetUtcNow().UtcDateTime, ct));
    }

    // Account by account: one that needs reconnecting is reported and the rest still go through.
    // Applying the same preview again only reaches the mail that was missed, the rest is already in the category.
    private static async Task<IResult> ApplyPreviewAsync(
        Guid id, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, IConfiguration config, TimeProvider clock,
        ILoggerFactory loggers, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        Preview? preview;
        Rule? rule;
        IReadOnlyList<string> accountIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            preview = await db.Previews.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.ExpiresAtUtc > now, ct);
            if (preview is null) return NotFound("Bản chạy thử đã hết hạn. Bấm Chạy thử lại.");
            rule = await db.Rules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == preview.RuleId, ct);
            if (rule is null) return NotFound("Không còn luật này.");
            accountIds = await RulePreview.AccountsOfAsync(db, preview, ct);
        }

        var options = RuleOptions.FromConfig(config);
        var log = loggers.CreateLogger(typeof(RulePreview));
        var (applied, skipped, failed) = await PerAccount.ApplyAsync(accountIds, accountId =>
            AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (db, _, gmail) =>
                Results.Ok(await RulePreview.ApplyAsync(db, RulePreview.IdsOf(preview), rule, accountId, quotas.Mailbox(gmail, accountId), options, now, log, ct))),
            log, ct);

        if (failed.Count == 0)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.Previews.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
        }
        return Results.Ok(new { applied, skipped, failed });
    }

    private static async Task<IResult> ResumeRulesAsync(string id, IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var account = await db.Accounts.FindAsync([id], ct);
        if (account is null) return NotFound("Không còn tài khoản này.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (account.RulesPausedUntilUtc is not { } until || until <= now)
            return Results.Problem("Luật của tài khoản này đang chạy, không cần bật lại.", statusCode: StatusCodes.Status409Conflict);

        // A past value starts a fresh hourly window from now; a backlog over the cap pauses again after one full window's worth.
        account.RulesPausedUntilUtc = now;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult?> ApplyAsync(TidyboxDb db, Rule rule, RuleInput input, CancellationToken ct)
    {
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength) return BadRequest($"Tên luật cần từ 1 đến {MaxNameLength} ký tự.");
        if (!Categories.IsKnown(input.Category)) return BadRequest("Nhóm không hợp lệ.");

        string?[] lists = [input.FromPattern, input.DomainPattern, input.SubjectContains, input.ListIdPattern];
        if (lists.Any(l => l?.Length > MaxListLength)) return BadRequest($"Mỗi ô điều kiện tối đa {MaxListLength} ký tự.");
        if (input.SubjectRegex?.Length > MaxRegexLength) return BadRequest($"Biểu thức tiêu đề tối đa {MaxRegexLength} ký tự.");
        if (lists.Append(input.SubjectRegex).All(string.IsNullOrWhiteSpace) && input.HasUnsubscribe is null)
            return BadRequest("Luật cần ít nhất một điều kiện.");

        var accountIds = (input.AccountIds ?? []).Distinct().ToArray();
        if (accountIds.Length > 0 && await db.Accounts.CountAsync(a => accountIds.Contains(a.Id), ct) != accountIds.Length)
            return BadRequest("Có tài khoản không còn tồn tại.");

        rule.Name = name;
        rule.Enabled = input.Enabled;
        rule.AccountIdsJson = JsonSerializer.Serialize(accountIds);
        rule.Combinator = input.Combinator;
        rule.FromPattern = Blank(input.FromPattern);
        rule.DomainPattern = Blank(input.DomainPattern);
        rule.SubjectContains = Blank(input.SubjectContains);
        rule.SubjectRegex = Blank(input.SubjectRegex);
        rule.ListIdPattern = Blank(input.ListIdPattern);
        rule.HasUnsubscribe = input.HasUnsubscribe;
        rule.Category = input.Category;
        rule.MarkRead = input.MarkRead;
        rule.MarkImportant = input.MarkImportant;
        rule.NoAi = input.NoAi;

        try
        {
            CompiledRule.From(rule);
        }
        catch (ArgumentException)
        {
            return BadRequest("Biểu thức tiêu đề (regex) không hợp lệ.");
        }
        return null;
    }

    private static object ToView(Rule r) => new
    {
        r.Id, r.Name, r.Priority, r.Enabled, AccountIds = JsonSerializer.Deserialize<string[]>(r.AccountIdsJson) ?? [],
        r.Combinator, r.FromPattern, r.DomainPattern, r.SubjectContains, r.SubjectRegex, r.ListIdPattern, r.HasUnsubscribe,
        r.Category, r.MarkRead, r.MarkImportant, r.NoAi, r.IsTemplate,
    };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult BadRequest(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);

    private static IResult NotFound(string message) => Results.Problem(message, statusCode: StatusCodes.Status404NotFound);
}
