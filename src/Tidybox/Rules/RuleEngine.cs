using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tidybox.Data;

namespace Tidybox.Rules;

public sealed record MailFacts(
    string AccountId, string? FromAddress, string? FromDomain, string? Subject, string? ListId, bool HasUnsubscribe, string? CurrentCategory)
{
    public static MailFacts Of(Message message, string? currentCategory = null) => new(
        message.AccountId, message.FromAddress, message.FromDomain, message.Subject, message.ListId, message.HasUnsubscribe, currentCategory);
}

public sealed class CompiledRule
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly char[] ListSeparators = [',', ';', '\n', '\r'];

    private readonly HashSet<string> _accountIds;
    private readonly Regex[] _from;
    private readonly Func<string?, bool>[] _domains;
    private readonly string[] _subjectWords;
    private readonly Regex? _subjectRegex;
    private readonly Func<string?, bool>[] _listIds;

    private CompiledRule(Rule rule)
    {
        Rule = rule;
        _accountIds = [.. JsonSerializer.Deserialize<string[]>(rule.AccountIdsJson) ?? []];
        _from = [.. Split(rule.FromPattern).Select(Glob)];
        _domains = [.. Split(rule.DomainPattern).Select(DomainMatcher)];
        _subjectWords = [.. Split(rule.SubjectContains).Select(Categories.Fold)];
        _subjectRegex = string.IsNullOrWhiteSpace(rule.SubjectRegex) ? null : SubjectRegex(rule.SubjectRegex);
        _listIds = [.. Split(rule.ListIdPattern).Select(DomainMatcher)];
    }

    public Rule Rule { get; }

    // Throws ArgumentException for a regex that does not compile, which is what the API reports back.
    public static CompiledRule From(Rule rule) => new(rule);

    public static async Task<List<CompiledRule>> LoadEnabledAsync(TidyboxDb db, CancellationToken ct) =>
        (await db.Rules.AsNoTracking().Where(r => r.Enabled).OrderBy(r => r.Priority).ThenBy(r => r.Id).ToListAsync(ct))
            .Select(From).ToList();

    public bool Matches(MailFacts mail)
    {
        if (_accountIds.Count > 0 && !_accountIds.Contains(mail.AccountId)) return false;

        var checks = new List<bool>(6);
        if (_from.Length > 0) checks.Add(mail.FromAddress is { } from && _from.Any(r => SafeMatch(r, from)));
        if (_domains.Length > 0) checks.Add(_domains.Any(m => m(mail.FromDomain)));
        if (_subjectWords.Length > 0) checks.Add(mail.Subject is { } s && Categories.Fold(s) is var folded && _subjectWords.Any(folded.Contains));
        if (_subjectRegex is not null) checks.Add(mail.Subject is { } subject && SafeMatch(_subjectRegex, subject));
        if (_listIds.Length > 0) checks.Add(_listIds.Any(m => m(ListIdValue(mail.ListId))));
        if (Rule.HasUnsubscribe is { } wanted) checks.Add(mail.HasUnsubscribe == wanted);

        // A rule with no condition never matches, so an empty form cannot label a whole mailbox.
        if (checks.Count == 0) return false;
        return Rule.Combinator == Combinator.And ? checks.All(c => c) : checks.Any(c => c);
    }

    // A sender pattern such as *@shop.example names the whole domain as well; one address there does not.
    public bool CoversDomain(string domain) => _domains.Any(m => m(domain)) || _from.Any(r => SafeMatch(r, $"*@{domain}"));

    public static string[] Split(string? list) =>
        list?.Split(ListSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    // "shop.vn" matches shop.vn and any subdomain; a pattern with * is a wildcard over the whole value.
    private static Func<string?, bool> DomainMatcher(string pattern)
    {
        if (pattern.Contains('*'))
        {
            var glob = Glob(pattern);
            return value => value is not null && SafeMatch(glob, value);
        }
        return value => value is not null
            && (value.Equals(pattern, StringComparison.OrdinalIgnoreCase) || value.EndsWith("." + pattern, StringComparison.OrdinalIgnoreCase));
    }

    private const RegexOptions Linear = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static Regex Glob(string pattern) => new($"^{Regex.Escape(pattern).Replace(@"\*", ".*")}$", Linear, RegexTimeout);

    // Linear time where the pattern allows it; backreferences and lookarounds need the backtracking engine and its timeout.
    private static Regex SubjectRegex(string pattern)
    {
        try
        {
            return new Regex(pattern, Linear, RegexTimeout);
        }
        catch (NotSupportedException)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        }
    }

    private static bool SafeMatch(Regex regex, string value)
    {
        try
        {
            return regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    // "News <news.shop.example>" -> "news.shop.example"
    private static string? ListIdValue(string? listId)
    {
        if (listId is null) return null;
        var open = listId.LastIndexOf('<');
        var close = listId.LastIndexOf('>');
        return open >= 0 && close > open ? listId[(open + 1)..close].Trim() : listId.Trim();
    }
}

public static class RuleEngine
{
    public static readonly string[] DefaultPaymentKeywords =
    [
        "hoá đơn", "hóa đơn", "biên nhận", "biên lai", "thanh toán", "giao dịch", "sao kê", "đơn hàng", "thuê bao", "gia hạn",
        "invoice", "receipt", "payment", "order", "statement", "transaction", "subscription",
    ];

    // D2: the first matching rule wins. D11: a junk rule never takes payment mail, meaning mail with a payment word or mail
    // another rule would file as a bill, subscription or order; the mail falls through to the next rule.
    public static CompiledRule? FirstMatch(IReadOnlyList<CompiledRule> rules, MailFacts mail, IReadOnlyList<string> paymentKeywords)
    {
        var matching = rules.Where(r => r.Matches(mail)).ToList();
        var payment = IsPayment(mail, paymentKeywords) || matching.Any(r => Categories.Payment.Contains(r.Rule.Category));
        return matching.FirstOrDefault(r => !(payment && r.Rule.Category == Categories.Junk));
    }

    public static bool IsPayment(MailFacts mail, IReadOnlyList<string> paymentKeywords)
    {
        if (Categories.Payment.Contains(mail.CurrentCategory)) return true;
        var text = Categories.Fold($"{mail.Subject} {mail.FromAddress}");
        return paymentKeywords.Any(k => text.Contains(Categories.Fold(k)));
    }
}
