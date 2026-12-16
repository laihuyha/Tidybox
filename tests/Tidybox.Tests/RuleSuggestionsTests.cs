using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Tests;

public sealed class RuleSuggestionsTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private int _next;

    public RuleSuggestionsTests()
    {
        using var db = _db.Create();
        db.Accounts.Add(new Account { Id = "acct-1", Email = "me@example.com", HistoryId = 1, ConnectedAtUtc = DateTime.UtcNow });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ThreeMailsFiledByHandInOneGroup_SuggestARuleForTheirDomain()
    {
        await FileAsync("shop.example", Categories.Orders, ClassificationSource.User, times: 3);
        await FileAsync("other.example", Categories.Bills, ClassificationSource.User, times: 2);
        await FileAsync("ai.example", Categories.Bills, ClassificationSource.Ai, times: 5);

        Assert.Equal([new RuleSuggestion("shop.example", Categories.Orders, 3)], await ListAsync());
    }

    [Fact]
    public async Task ASharedMailProvider_IsNeverSuggested()
    {
        await FileAsync("gmail.com", Categories.Work, ClassificationSource.User, times: 4);

        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task ADomainFiledInTwoGroups_IsNotSuggested()
    {
        await FileAsync("shop.example", Categories.Orders, ClassificationSource.User, times: 3);
        await FileAsync("shop.example", Categories.Promotions, ClassificationSource.User, times: 1);

        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task ADomainARuleAlreadyNames_IsNotSuggestedEvenWhenTheRuleIsOff()
    {
        await FileAsync("mail.shop.example", Categories.Orders, ClassificationSource.User, times: 3);
        await using (var db = _db.Create())
        {
            db.Rules.Add(new Rule { Name = "Shop", Enabled = false, DomainPattern = "shop.example", Category = Categories.Orders });
            await db.SaveChangesAsync();
        }

        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task ADomainASenderPatternCovers_IsNotSuggested_ButOneAddressThereDoesNotCoverIt()
    {
        await FileAsync("shop.example", Categories.Orders, ClassificationSource.User, times: 3);
        await FileAsync("bank.example", Categories.Bills, ClassificationSource.User, times: 3);
        await using (var db = _db.Create())
        {
            db.Rules.Add(new Rule { Name = "Shop", Enabled = true, FromPattern = "*@shop.example", Category = Categories.Orders });
            db.Rules.Add(new Rule { Name = "Bank", Enabled = true, FromPattern = "alerts@bank.example", Category = Categories.Bills });
            await db.SaveChangesAsync();
        }

        Assert.Equal([new RuleSuggestion("bank.example", Categories.Bills, 3)], await ListAsync());
    }

    private async Task<IReadOnlyList<RuleSuggestion>> ListAsync()
    {
        await using var db = _db.Create();
        return await RuleSuggestions.ListAsync(db, CancellationToken.None);
    }

    private async Task FileAsync(string domain, string category, ClassificationSource source, int times)
    {
        await using var db = _db.Create();
        for (var i = 0; i < times; i++)
        {
            var message = new Message
            {
                AccountId = "acct-1", GmailId = $"g{++_next}", LabelIdsJson = "[]", FromAddress = $"news@{domain}", FromDomain = domain, IsInbound = true,
                State = MessageState.Skipped,
            };
            db.Messages.Add(message);
            await db.SaveChangesAsync();
            db.Classifications.Add(new Classification { MessageId = message.Id, Category = category, Source = source, UpdatedAtUtc = DateTime.UtcNow });
        }
        await db.SaveChangesAsync();
    }
}
