using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Tests;

public sealed class SeedsTests : IDisposable
{
    private readonly SqliteTestDb _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task EmptyTables_GetTheSecurityRuleAndServices()
    {
        await using (var db = _db.Create())
            await Seeds.LoadOnceAsync(db, Seeds.DefaultPath, CancellationToken.None);

        await using var check = _db.Create();
        var rule = await check.Rules.SingleAsync();
        Assert.Equal((Categories.Security, true, true, true, Combinator.Or), (rule.Category, rule.Enabled, rule.NoAi, rule.IsTemplate, rule.Combinator));
        Assert.Contains("security alert", rule.SubjectContains);
        var facebook = await check.ServiceDomains.SingleAsync(s => s.Domain == "facebookmail.com");
        Assert.Equal(("Facebook", false, ServiceSource.Seed), (facebook.Name, facebook.IsBank, facebook.Source));
        Assert.True((await check.ServiceDomains.SingleAsync(s => s.Domain == "vietcombank.com.vn")).IsBank);
    }

    [Fact]
    public async Task DeletingEverything_DoesNotBringTheSeedBack()
    {
        await using (var db = _db.Create())
        {
            await Seeds.LoadOnceAsync(db, Seeds.DefaultPath, CancellationToken.None);
            await db.Rules.ExecuteDeleteAsync();
            await db.ServiceDomains.ExecuteDeleteAsync();
        }

        await using (var db = _db.Create())
            await Seeds.LoadOnceAsync(db, Seeds.DefaultPath, CancellationToken.None);

        await using var check = _db.Create();
        Assert.Empty(await check.Rules.ToListAsync());
        Assert.Empty(await check.ServiceDomains.ToListAsync());
    }

    [Fact]
    public async Task TablesWithData_AreLeftAlone()
    {
        await using (var db = _db.Create())
        {
            db.ServiceDomains.Add(new ServiceDomain { Domain = "mine.example", Name = "Mine", Source = ServiceSource.User });
            await db.SaveChangesAsync();
            await Seeds.LoadOnceAsync(db, Seeds.DefaultPath, CancellationToken.None);
        }

        await using var check = _db.Create();
        Assert.Equal("mine.example", (await check.ServiceDomains.SingleAsync()).Domain);
        Assert.Empty(await check.Rules.ToListAsync());
    }
}
