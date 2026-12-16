using System.Security.Cryptography;
using Google.Apis.Json;
using Google.Apis.Util.Store;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;

namespace Tidybox.Accounts;

public sealed class SqliteDataStore(
    IDbContextFactory<TidyboxDb> dbFactory, IDataProtectionProvider protection, ILogger<SqliteDataStore> log) : IDataStore
{
    private readonly IDataProtector _protector = protection.CreateProtector("Tidybox.GoogleToken.v1");

    public async Task StoreAsync<T>(string key, T value)
    {
        var protectedJson = _protector.Protect(NewtonsoftJsonSerializer.Instance.Serialize(value));
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.GoogleTokens.FindAsync(RowKey<T>(key));
        if (row is null)
            db.GoogleTokens.Add(new GoogleToken { Key = RowKey<T>(key), ProtectedJson = protectedJson });
        else
            row.ProtectedJson = protectedJson;
        await db.SaveChangesAsync();
    }

    public async Task<T> GetAsync<T>(string key)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await db.GoogleTokens.AsNoTracking().SingleOrDefaultAsync(t => t.Key == RowKey<T>(key));
        if (row is null) return default!;
        try
        {
            return NewtonsoftJsonSerializer.Instance.Deserialize<T>(_protector.Unprotect(row.ProtectedJson));
        }
        catch (CryptographicException)
        {
            log.LogWarning("Token {Key} cannot be decrypted (keys lost or another Windows user); dropping it", row.Key);
            await db.GoogleTokens.Where(t => t.Key == row.Key).ExecuteDeleteAsync();
            return default!;
        }
    }

    public async Task DeleteAsync<T>(string key)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.GoogleTokens.Where(t => t.Key == RowKey<T>(key)).ExecuteDeleteAsync();
    }

    public async Task ClearAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.GoogleTokens.ExecuteDeleteAsync();
    }

    public async Task DeleteAbandonedPendingAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.GoogleTokens.Where(t => t.Key.Contains(":" + GmailAuth.PendingUserPrefix)).ExecuteDeleteAsync();
    }

    private static string RowKey<T>(string key) => $"{typeof(T).Name}:{key}";
}
