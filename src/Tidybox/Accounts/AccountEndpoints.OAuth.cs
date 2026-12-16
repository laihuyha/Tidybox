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
    private static IResult Connect(GmailAuth auth, OAuthStateStore states, AppUrls urls)
    {
        var flow = auth.TryGetFlow();
        if (flow is null) return Results.Problem("Chưa có client_secret.json.", statusCode: StatusCodes.Status409Conflict);

        var request = flow.CreateAuthorizationCodeRequest(urls.OAuthRedirect, out var codeVerifier);
        request.State = states.Add(codeVerifier);
        return Results.Ok(new { url = request.Build().AbsoluteUri });
    }

    private static async Task<IResult> CallbackAsync(
        string? state, string? code, string? error,
        GmailAuth auth, OAuthStateStore states, AppUrls urls, IDbContextFactory<TidyboxDb> dbFactory,
        TimeProvider clock, ILogger<GmailAuth> log, CancellationToken ct)
    {
        var pending = states.Take(state);
        if (pending is null) return BackToHome("state");
        if (error is not null || string.IsNullOrEmpty(code)) return BackToHome("denied");
        var flow = auth.TryGetFlow();
        if (flow is null) return BackToHome("setup");

        var tempUserId = GmailAuth.PendingUserPrefix + Guid.NewGuid().ToString("N");
        try
        {
            var token = await flow.ExchangeCodeForTokenAsync(tempUserId, code, pending.CodeVerifier, urls.OAuthRedirect, ct);
            // The code is single-use: finish even if the tab closes, or the new grant is stranded at Google.
            if (!GmailAuth.HasGmailScope(token.Scope))
            {
                await TryRevokeAsync(flow, tempUserId, token, log);
                return BackToHome("scope");
            }
            await SaveAccountAsync(flow, tempUserId, token, dbFactory, clock);
            return BackToHome(null);
        }
        catch (TokenResponseException ex)
        {
            log.LogWarning("OAuth token exchange failed: {Error}", ex.Error?.Error);
            return BackToHome("exchange");
        }
        catch (GoogleApiException ex)
        {
            log.LogWarning("Gmail getProfile failed: {Status} {Reason}: {Message}",
                ex.HttpStatusCode, ex.Error?.Errors?.FirstOrDefault()?.Reason, ex.Error?.Message);
            return BackToHome("profile");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError("OAuth callback failed: {Type}", ex.GetType().Name);
            return BackToHome("internal");
        }
        finally
        {
            await TryDeleteTempTokenAsync(flow, tempUserId, log);
        }
    }

    private static async Task SaveAccountAsync(
        IAuthorizationCodeFlow flow, string tempUserId, TokenResponse token, IDbContextFactory<TidyboxDb> dbFactory, TimeProvider clock)
    {
        using var gmail = GmailAuth.CreateGmail(flow, tempUserId, token);
        var profile = await gmail.Users.GetProfile("me").ExecuteAsync(CancellationToken.None);

        await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Email == profile.EmailAddress, CancellationToken.None);
        var isNew = account is null;
        if (account is null)
        {
            account = new Account { Id = Guid.NewGuid().ToString("N"), Email = profile.EmailAddress, ConnectedAtUtc = clock.GetUtcNow().UtcDateTime };
            db.Accounts.Add(account);
            // Only reads Gmail: the scan stores old mail and waits for Áp dụng before any label changes.
            db.ResortJobs.Add(new ResortJob
            {
                AccountId = account.Id, FromUtc = null, ToUtc = account.ConnectedAtUtc, State = ResortState.Queued, CreatedAtUtc = account.ConnectedAtUtc,
            });
        }
        account.HistoryId ??= profile.HistoryId;
        account.Status = AccountStatus.Connected;
        // Token before status: the poller marks a Connected account without a token as needing to reconnect.
        await flow.DataStore.StoreAsync(account.Id, token);
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch when (isNew)
        {
            await flow.DataStore.DeleteAsync<TokenResponse>(account.Id);
            throw;
        }
    }

    private static async Task TryRevokeAsync(IAuthorizationCodeFlow flow, string userId, TokenResponse token, ILogger log)
    {
        try
        {
            await flow.RevokeTokenAsync(userId, token.AccessToken, CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.LogWarning("Revoking an under-scoped grant failed: {Type}", ex.GetType().Name);
        }
    }

    private static async Task TryDeleteTempTokenAsync(IAuthorizationCodeFlow flow, string tempUserId, ILogger log)
    {
        try
        {
            await flow.DataStore.DeleteAsync<TokenResponse>(tempUserId);
        }
        catch (Exception ex)
        {
            log.LogWarning("Deleting the temporary OAuth token failed: {Type}", ex.GetType().Name);
        }
    }

    private static IResult BackToHome(string? errorCode) =>
        Results.Redirect(errorCode is null ? "/?connected=1" : $"/?error={errorCode}");
}
