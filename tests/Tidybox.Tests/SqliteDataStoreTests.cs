using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Accounts;

namespace Tidybox.Tests;

public sealed class SqliteDataStoreTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly EphemeralDataProtectionProvider _protection = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task GetAsync_MissingKey_ReturnsNull()
    {
        Assert.Null(await CreateStore().GetAsync<TokenResponse>("nobody"));
    }

    [Fact]
    public async Task RekeyFromPendingToAccount_KeepsOnlyAccountToken()
    {
        var store = CreateStore();
        var token = new TokenResponse { AccessToken = "a1", RefreshToken = "r1" };

        await store.StoreAsync("pending-x", token);
        await store.StoreAsync("acct-1", token);
        await store.DeleteAsync<TokenResponse>("pending-x");

        Assert.Equal("r1", (await store.GetAsync<TokenResponse>("acct-1"))?.RefreshToken);
        Assert.Null(await store.GetAsync<TokenResponse>("pending-x"));
    }

    [Fact]
    public async Task StoreAsync_Overwrites()
    {
        var store = CreateStore();
        await store.StoreAsync("acct-1", new TokenResponse { RefreshToken = "old" });
        await store.StoreAsync("acct-1", new TokenResponse { RefreshToken = "new" });

        Assert.Equal("new", (await store.GetAsync<TokenResponse>("acct-1"))?.RefreshToken);
    }

    [Fact]
    public async Task GetAsync_UndecryptableToken_IsDroppedAndReturnsNull()
    {
        await CreateStore().StoreAsync("acct-1", new TokenResponse { RefreshToken = "r1" });

        Assert.Null(await CreateStore(new EphemeralDataProtectionProvider()).GetAsync<TokenResponse>("acct-1"));
        Assert.Null(await CreateStore().GetAsync<TokenResponse>("acct-1"));
    }

    [Fact]
    public async Task DeleteAbandonedPendingAsync_KeepsAccountTokens()
    {
        var store = CreateStore();
        await store.StoreAsync(GmailAuth.PendingUserPrefix + "x", new TokenResponse { RefreshToken = "p" });
        await store.StoreAsync("acct-1", new TokenResponse { RefreshToken = "r1" });

        await store.DeleteAbandonedPendingAsync();

        Assert.Null(await store.GetAsync<TokenResponse>(GmailAuth.PendingUserPrefix + "x"));
        Assert.NotNull(await store.GetAsync<TokenResponse>("acct-1"));
    }

    private SqliteDataStore CreateStore(IDataProtectionProvider? protection = null) =>
        new(_db.Factory, protection ?? _protection, NullLogger<SqliteDataStore>.Instance);
}
