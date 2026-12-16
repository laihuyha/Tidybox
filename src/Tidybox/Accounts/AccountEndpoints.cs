using System.Diagnostics;
using System.Net;
using Google;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Accounts;

public static partial class AccountEndpoints
{
    public static void MapAccountEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/accounts").AddEndpointFilter<Tidybox.Logging.UserActionFilter>();
        api.MapGet("/", ListAsync);
        api.MapPost("/connect", Connect);
        api.MapPost("/{id}/probe", ProbeAsync);
        api.MapPost("/{id}/claude-login-check", ClaudeLoginCheckAsync);
        api.MapPost("/{id}/google-notices", GoogleNoticesAsync);
        api.MapPost("/{id}/coverage", (string id, GmailAuth auth, GmailQuotas quotas, IDbContextFactory<TidyboxDb> dbFactory, IConfiguration config,
            CancellationToken ct) => WithAccountAsync(id, auth, dbFactory, ct, async (db, account, gmail) =>
                Results.Ok(await Coverage.MeasureAsync(db, account, quotas.Mailbox(gmail, account.Id), Ai.AiOptions.FromConfig(config), ct))));
        app.MapGet(AppUrls.CallbackPath, CallbackAsync);
    }

    // Google's notices about the user's Google accounts (deletion, recovery, inactivity), read from Gmail itself:
    // most older mail was stored without a snippet. A fixed query, so this never becomes a general mail reader.
    private const string GoogleNoticeQuery =
        "from:google.com (xoá OR xóa OR deleted OR deletion OR recoverable OR \"khôi phục\" OR inactive OR \"không hoạt động\" OR \"giữ lại\" OR \"welcome back\" OR \"chào mừng bạn trở lại\")";
    private const int MaxNotices = 500;

    private static Task<IResult> GoogleNoticesAsync(
        string id, GmailAuth auth, GmailQuotas quotas, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct) =>
        WithAccountAsync(id, auth, dbFactory, ct, async (_, account, gmail) =>
        {
            var mailbox = quotas.Mailbox(gmail, account.Id);
            var ids = new List<string>();
            string? page = null;
            do
            {
                var found = await mailbox.ListMessageIdsAsync(GoogleNoticeQuery, page, ct);
                ids.AddRange(found.Ids);
                page = found.NextPageToken;
            } while (page is not null && ids.Count < MaxNotices);

            var notices = new List<object>();
            foreach (var messageId in ids.Take(MaxNotices))
            {
                if (await mailbox.GetMetadataAsync(messageId, ct) is not { } meta) continue;
                string? Header(string name) => meta.Headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
                notices.Add(new { messageId, receivedUtc = meta.InternalDateUtc, from = Header("From"), subject = Header("Subject"), snippet = Snippets.Clean(meta.Snippet) });
            }
            return Results.Ok(new { account.Email, found = ids.Count, notices });
        });

    private static async Task<IResult> ListAsync(IDbContextFactory<TidyboxDb> dbFactory, SyncHealth health, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Email)
            .Select(a => new
            {
                a.Id, a.Email, a.Status, a.ConnectedAtUtc, a.LastSyncAtUtc, a.GapFromUtc, a.GapToUtc, a.InboxUnread,
                RulesPaused = a.RulesPausedUntilUtc != null && a.RulesPausedUntilUtc > now,
                // What the rules look at once resumed; counted only while paused.
                RulesHeld = a.RulesPausedUntilUtc != null && a.RulesPausedUntilUtc > now
                    ? db.Messages.Count(m => m.AccountId == a.Id && m.State == MessageState.New) : 0,
                // Sync follows history from the moment of connecting; mail before that comes in only through a whole-mailbox resort.
                OldMail = db.ResortJobs.Any(j => j.AccountId == a.Id && j.FromUtc == null && j.ToUtc >= a.ConnectedAtUtc && j.State == ResortState.Done) ? "loaded"
                    : db.ResortJobs.Any(j => j.AccountId == a.Id && j.FromUtc == null && j.ToUtc >= a.ConnectedAtUtc && (j.State == ResortState.Queued || j.State == ResortState.Running))
                        ? "loading" : "missing",
            })
            .ToListAsync(ct);
        return Results.Ok(accounts.Select(a => new
        {
            a.Id, a.Email, a.Status, a.ConnectedAtUtc, a.LastSyncAtUtc, a.GapFromUtc, a.GapToUtc, a.InboxUnread,
            a.RulesPaused, a.RulesHeld, a.OldMail,
            SyncError = health.ProblemOf(a.Id)?.Reason,
        }));
    }

    private static Task<IResult> ProbeAsync(string id, GmailAuth auth, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct) =>
        WithAccountAsync(id, auth, dbFactory, ct, async (_, account, gmail) =>
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                var profile = await gmail.Users.GetProfile("me").ExecuteAsync(ct);
                var profileMs = stopwatch.ElapsedMilliseconds;

                var history = gmail.Users.History.List("me");
                history.StartHistoryId = account.HistoryId ?? profile.HistoryId;
                history.MaxResults = 100;
                var page = await history.ExecuteAsync(ct);

                return Results.Ok(new
                {
                    profile.EmailAddress,
                    profile.MessagesTotal,
                    currentHistoryId = profile.HistoryId,
                    startHistoryId = history.StartHistoryId,
                    historyRecords = page.History?.Count ?? 0,
                    hasMorePages = page.NextPageToken is not null,
                    lastSyncAtUtc = account.LastSyncAtUtc,
                    profileMs,
                    totalMs = stopwatch.ElapsedMilliseconds,
                });
            }
            catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
            {
                return Results.Ok(new { historyExpired = true, startHistoryId = account.HistoryId });
            }
        });

    private static Task<IResult> ClaudeLoginCheckAsync(
        string id, GmailAuth auth, GmailQuotas quotas, IDbContextFactory<TidyboxDb> dbFactory, IConfiguration config, CancellationToken ct) =>
        WithAccountAsync(id, auth, dbFactory, ct, async (db, account, gmail) =>
        {
            var mailbox = new GmailMailbox(gmail, quotas.For(account.Id));
            var messageId = await mailbox.FindLatestAsync($"subject:\"{ClaudeLoginRule.Subject}\"", ct);
            var message = messageId is null ? null : await mailbox.GetMetadataAsync(messageId, ct);
            if (message is null)
                return Results.Problem("Chưa có thư nào tiêu đề này trong tài khoản.", statusCode: StatusCodes.Status404NotFound);

            var options = ClaudeLoginOptions.FromConfig(config);
            var facts = ClaudeLoginRule.Inspect(message.Headers);
            var label = await db.GmailLabels.FindAsync([account.Id, options.LabelName], ct);
            return Results.Ok(new
            {
                messageId,
                subjectMatches = ClaudeLoginRule.SubjectMatches(message.Headers),
                fromDomain = facts.FromDomain,
                authServId = facts.AuthServId,
                dmarc = facts.Dmarc,
                dmarcHeaderFrom = facts.DmarcHeaderFrom,
                configuredDomain = options.FromDomain,
                labelName = options.LabelName,
                verdict = ClaudeLoginRule.Check(message.Headers, options.FromDomain),
                hasLabel = label is not null && message.LabelIds.Contains(label.GmailLabelId),
            });
        });

    internal static async Task<IResult> WithAccountAsync(
        string id, GmailAuth auth, IDbContextFactory<TidyboxDb> dbFactory, CancellationToken ct,
        Func<TidyboxDb, Account, GmailService, Task<IResult>> action)
    {
        var flow = auth.TryGetFlow();
        if (flow is null) return Results.Problem("Chưa có client_secret.json.", statusCode: StatusCodes.Status409Conflict);

        using var accountLock = await auth.Locks.AcquireAsync(id, ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var account = await db.Accounts.FindAsync([id], ct);
        if (account is null) return Results.NotFound();

        var token = await flow.LoadTokenAsync(id, ct);
        if (token is null) return await NeedsReauthAsync(db, account, ct);

        using var gmail = GmailAuth.CreateGmail(flow, id, token);
        try
        {
            return await action(db, account, gmail);
        }
        catch (TokenResponseException ex) when (GmailAuth.NeedsReauth(ex))
        {
            return await NeedsReauthAsync(db, account, ct);
        }
        catch (TokenResponseException)
        {
            return Results.Problem("Google đang lỗi, thử lại sau.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (GoogleApiException ex)
        {
            return Results.Problem(
                $"Gmail báo lỗi {(int)ex.HttpStatusCode} {ex.Error?.Errors?.FirstOrDefault()?.Reason}".TrimEnd(),
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            return Results.Problem("Không gọi được Gmail (lỗi mạng hoặc quá thời gian chờ). Thử lại sau.", statusCode: StatusCodes.Status504GatewayTimeout);
        }
    }

    private static async Task<IResult> NeedsReauthAsync(TidyboxDb db, Account account, CancellationToken ct)
    {
        account.Status = AccountStatus.NeedsReauth;
        await db.SaveChangesAsync(ct);
        return Results.Problem("Tài khoản cần kết nối lại.", statusCode: StatusCodes.Status409Conflict);
    }
}
