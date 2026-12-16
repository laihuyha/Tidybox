using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Google.Apis.Services;
using Tidybox.Sync;

namespace Tidybox.Accounts;

public sealed class GmailAuth(AppPaths paths, SqliteDataStore store, AccountLocks locks)
{
    public const string PendingUserPrefix = "pending-";

    private readonly Lock _gate = new();
    private PkceGoogleAuthorizationCodeFlow? _flow;

    public bool ClientSecretFound => File.Exists(paths.ClientSecret);

    public AccountLocks Locks => locks;

    public PkceGoogleAuthorizationCodeFlow? TryGetFlow()
    {
        if (_flow is not null) return _flow;
        if (!ClientSecretFound) return null;
        lock (_gate)
        {
            _flow ??= new PkceGoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
            {
                ClientSecrets = GoogleClientSecrets.FromFile(paths.ClientSecret).Secrets,
                Scopes = [GmailService.Scope.GmailModify],
                DataStore = store,
                Prompt = "consent",
            });
            return _flow;
        }
    }

    public static GmailService CreateGmail(IAuthorizationCodeFlow flow, string userId, TokenResponse token) =>
        new(new BaseClientService.Initializer
        {
            HttpClientInitializer = new UserCredential(flow, userId, token),
            ApplicationName = "Tidybox",
        });

    // Google.Apis has already deleted the stored token for any non-5xx refresh failure, so only reconnecting helps.
    public static bool NeedsReauth(TokenResponseException ex) => ex.StatusCode is null || (int)ex.StatusCode < 500;

    public static bool HasGmailScope(string? grantedScopes) =>
        grantedScopes?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(GmailService.Scope.GmailModify) == true;
}
