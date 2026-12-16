using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Tidybox.Accounts;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

public sealed record ServiceInput(string Domain, string Name, bool IsBank);

public static partial class RuleEndpoints
{
    // Mail the AI filed under "<group>/Khác" before its service was known moves to the service's own sub-label, same group.
    private static async Task<IResult> RelabelServiceAsync(
        string domain, IDbContextFactory<TidyboxDb> dbFactory, GmailAuth auth, GmailQuotas quotas, TimeProvider clock, ILoggerFactory loggers,
        CancellationToken ct)
    {
        var normalized = NormalizeDomain(domain);
        var suffix = "." + normalized;
        List<SameKindMove> moves;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (!await db.ServiceDomains.AnyAsync(s => s.Domain == normalized, ct)) return NotFound($"Chưa có dịch vụ {normalized}.");
            moves = await db.Classifications.Where(c => c.Source == ClassificationSource.Ai && c.Category != null)
                .Join(db.Messages.Where(m => !m.IsDeleted && (m.FromDomain == normalized || m.FromDomain!.EndsWith(suffix))),
                    c => c.MessageId, m => m.Id, (c, m) => new SameKindMove(m.Id, m.AccountId, c.Category!, c.Category!))
                .ToListAsync(ct);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var log = loggers.CreateLogger(typeof(RuleEndpoints));
        var total = await PerAccount.ApplyAsync(moves.Select(m => m.AccountId).Distinct(), accountId =>
            AccountEndpoints.WithAccountAsync(accountId, auth, dbFactory, ct, async (db, _, gmail) =>
            {
                var mailbox = quotas.Mailbox(gmail, accountId);
                var (outcome, removed) = await SameKind.MoveAsync(db, accountId, mailbox, moves, now, log, ct, ActionReasons.Service);
                await LabelPrune.AfterAsync(mailbox, removed, log, ct);
                return Results.Ok(outcome);
            }), log, ct);
        return Results.Ok(new { moved = total.Applied, skipped = total.Skipped, failed = total.Failed });
    }

    private static async Task<IResult> ListServicesAsync(IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return Results.Ok(await db.ServiceDomains.AsNoTracking().OrderBy(s => s.Name).ThenBy(s => s.Domain).ToListAsync(ct));
    }

    private static async Task<IResult> AddServiceAsync(ServiceInput input, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        if (ValidateService(input) is { } problem) return problem;
        var domain = NormalizeDomain(input.Domain);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.ServiceDomains.AnyAsync(s => s.Domain == domain, ct))
            return Results.Problem($"Domain {domain} đã có trong danh sách.", statusCode: StatusCodes.Status409Conflict);

        var service = new ServiceDomain { Domain = domain, Name = input.Name.Trim(), IsBank = input.IsBank, Source = ServiceSource.User };
        db.ServiceDomains.Add(service);
        await db.SaveChangesAsync(ct);
        return Results.Ok(service);
    }

    private static async Task<IResult> UpdateServiceAsync(string domain, ServiceInput input, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        if (ValidateService(input with { Domain = domain }) is { } problem) return problem;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var service = await db.ServiceDomains.FindAsync([NormalizeDomain(domain)], ct);
        if (service is null) return NotFound("Không còn domain này.");

        service.Name = input.Name.Trim();
        service.IsBank = input.IsBank;
        await db.SaveChangesAsync(ct);
        return Results.Ok(service);
    }

    private static async Task<IResult> DeleteServiceAsync(string domain, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var normalized = NormalizeDomain(domain);
        var deleted = await db.ServiceDomains.Where(s => s.Domain == normalized).ExecuteDeleteAsync(ct);
        return deleted == 0 ? NotFound("Không còn domain này.") : Results.NoContent();
    }

    private static IResult? ValidateService(ServiceInput input)
    {
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > MaxServiceNameLength || name.Contains('/'))
            return BadRequest($"Tên dịch vụ cần từ 1 đến {MaxServiceNameLength} ký tự, không có dấu /.");
        return DomainShape().IsMatch(NormalizeDomain(input.Domain ?? "")) ? null : BadRequest("Domain không hợp lệ, ví dụ: vietcombank.com.vn");
    }

    private static string NormalizeDomain(string domain) => domain.Trim().TrimStart('@').ToLowerInvariant();

    [GeneratedRegex(@"^(?=.{1,253}$)[a-z0-9-]+(\.[a-z0-9-]+)+$")]
    private static partial Regex DomainShape();
}
