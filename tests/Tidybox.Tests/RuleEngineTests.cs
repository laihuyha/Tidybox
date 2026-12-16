using System.Text;
using Tidybox.Data;
using Tidybox.Rules;

namespace Tidybox.Tests;

public sealed class RuleEngineTests
{
    private static readonly MailFacts Shop = new("a1", "ads@mail.shop.vn", "mail.shop.vn", "Khuyến mãi tháng 12", "Shop News <news.shop.vn>", true, null);

    [Fact]
    public void FirstMatchingRuleWins()
    {
        var first = Compile(new Rule { Name = "1", DomainPattern = "shop.vn", Category = Categories.Promotions });
        var second = Compile(new Rule { Name = "2", SubjectContains = "khuyến mãi", Category = Categories.Newsletters });

        Assert.Same(first, RuleEngine.FirstMatch([first, second], Shop, RuleEngine.DefaultPaymentKeywords));
    }

    [Fact]
    public void AndNeedsEveryCondition_OrNeedsOne()
    {
        var rule = new Rule { Name = "r", DomainPattern = "shop.vn", SubjectContains = "hoá đơn", Category = Categories.Bills };

        Assert.False(Compile(rule).Matches(Shop));
        rule.Combinator = Combinator.Or;
        Assert.True(Compile(rule).Matches(Shop));
    }

    [Fact]
    public void RuleWithoutConditions_NeverMatches()
    {
        Assert.False(Compile(new Rule { Name = "r", Category = Categories.Junk, Combinator = Combinator.Or }).Matches(Shop));
    }

    [Fact]
    public void AccountList_LimitsTheRule()
    {
        var rule = new Rule { Name = "r", DomainPattern = "shop.vn", Category = Categories.Junk, AccountIdsJson = """["a2"]""" };

        Assert.False(Compile(rule).Matches(Shop));
        Assert.True(Compile(rule).Matches(Shop with { AccountId = "a2" }));
    }

    [Theory]
    [InlineData("shop.vn", "shop.vn", true)]
    [InlineData("shop.vn", "mail.shop.vn", true)]
    [InlineData("shop.vn", "evilshop.vn", false)]
    [InlineData("*.shop.vn", "shop.vn", false)]
    [InlineData("other.vn, shop.vn", "shop.vn", true)]
    public void DomainPattern_MatchesSubdomainsButNotLookalikes(string pattern, string domain, bool expected)
    {
        var rule = Compile(new Rule { Name = "r", DomainPattern = pattern, Category = Categories.Junk });

        Assert.Equal(expected, rule.Matches(Shop with { FromDomain = domain }));
    }

    [Theory]
    [InlineData("KHUYẾN MÃI")]
    [InlineData("khuyen mai")]
    public void SubjectContains_IgnoresCaseAndDiacritics(string words)
    {
        Assert.True(Compile(new Rule { Name = "r", SubjectContains = words, Category = Categories.Promotions }).Matches(Shop));
    }

    [Fact]
    public void FromAndListIdPatterns_Match()
    {
        Assert.True(Compile(new Rule { Name = "r", FromPattern = "*@mail.shop.vn", Category = Categories.Promotions }).Matches(Shop));
        Assert.True(Compile(new Rule { Name = "r", ListIdPattern = "shop.vn", Category = Categories.Newsletters }).Matches(Shop));
        Assert.False(Compile(new Rule { Name = "r", HasUnsubscribe = false, Category = Categories.Newsletters }).Matches(Shop));
    }

    [Fact]
    public void SlowRegex_TimesOutAsNoMatch()
    {
        var rule = Compile(new Rule { Name = "r", SubjectRegex = "^(a+)+$", Category = Categories.Junk });

        Assert.False(rule.Matches(Shop with { Subject = new string('a', 40) + "!" }));
    }

    [Fact]
    public void BadRegex_IsRejectedWhenCompiled()
    {
        Assert.ThrowsAny<ArgumentException>(() => Compile(new Rule { Name = "r", SubjectRegex = "(", Category = Categories.Junk }));
    }

    [Theory]
    [InlineData("Hóa đơn tiền điện tháng 12", null)]
    [InlineData("Hoá đơn tiền điện tháng 12", null)]
    [InlineData("Hoa don tien dien", null)]
    [InlineData("Your RECEIPT", null)]
    [InlineData("Khuyến mãi", Categories.Subscriptions)]
    public void JunkRule_SkipsPaymentMailAndLetsTheNextRuleTakeIt(string subject, string? currentCategory)
    {
        var junk = Compile(new Rule { Name = "junk", DomainPattern = "shop.vn", Category = Categories.Junk });
        var orders = Compile(new Rule { Name = "orders", DomainPattern = "shop.vn", Category = Categories.Orders });

        var match = RuleEngine.FirstMatch([junk, orders], Shop with { Subject = subject, CurrentCategory = currentCategory }, RuleEngine.DefaultPaymentKeywords);

        Assert.Same(orders, match);
    }

    [Fact]
    public void JunkRule_LeavesMailThatALaterRuleFilesAsAnOrder()
    {
        var junk = Compile(new Rule { Name = "junk", DomainPattern = "shop.vn", Category = Categories.Junk });
        var orders = Compile(new Rule { Name = "orders", SubjectContains = "đã giao", Category = Categories.Orders });

        var match = RuleEngine.FirstMatch([junk, orders], Shop with { Subject = "Đơn 2412ABC đã giao thành công" }, RuleEngine.DefaultPaymentKeywords);

        Assert.Same(orders, match);
    }

    [Fact]
    public void JunkRule_TakesOrdinaryMail()
    {
        var junk = Compile(new Rule { Name = "junk", DomainPattern = "shop.vn", Category = Categories.Junk });

        Assert.Same(junk, RuleEngine.FirstMatch([junk], Shop, RuleEngine.DefaultPaymentKeywords));
    }

    [Theory]
    [InlineData(Categories.Security, "security.facebookmail.com", true, "Hub/Bảo mật/Facebook")]
    [InlineData(Categories.Security, "facebookmail.com", false, "Hub/Bảo mật/Khác")]
    [InlineData(Categories.Bills, "info.vietcombank.com.vn", true, "Hub/Hoá đơn/Ngân hàng/Vietcombank")]
    [InlineData(Categories.Bills, "unknown.example", true, "Hub/Hoá đơn/Khác")]
    [InlineData(Categories.Other, "unknown.example", true, "Hub/Khác")]
    [InlineData(Categories.Other, "security.facebookmail.com", true, "Hub/Khác")]
    [InlineData(Categories.Other, null, false, "Hub/Khác")]
    public void LabelPath_NamesTheServiceOnlyWhenDmarcVouchesForIt(string category, string? domain, bool dmarcPass, string expected)
    {
        var services = new Dictionary<string, ServiceDomain>(StringComparer.OrdinalIgnoreCase)
        {
            ["facebookmail.com"] = new() { Domain = "facebookmail.com", Name = "Facebook" },
            ["vietcombank.com.vn"] = new() { Domain = "vietcombank.com.vn", Name = "Vietcombank", IsBank = true },
        };

        Assert.Equal(expected, Categories.LabelPath(category, domain, dmarcPass, services));
    }

    [Fact]
    public void CategoryOf_ReadsHubLabelsInAnyCaseOrUnicodeForm()
    {
        Assert.Equal(Categories.Bills, Categories.Of("hub/" + Categories.Bills.Normalize(NormalizationForm.FormD) + "/EVN"));
        Assert.Null(Categories.Of("Hub/!Claude-Login"));
        Assert.Null(Categories.Of("Hub"));
        Assert.Null(Categories.Of("Work/Hoá đơn"));
    }

    private static CompiledRule Compile(Rule rule) => CompiledRule.From(rule);
}
