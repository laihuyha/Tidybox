using Microsoft.EntityFrameworkCore;
using Tidybox.Ai;
using Tidybox.Data;

namespace Tidybox.Rules;

public sealed record RuleSuggestion(string Domain, string Category, int Count);

// D23: a domain whose mail the person filed by hand at least 3 times, always in one category, and that no rule names yet
// (a switched-off rule counts: the person already decided about that domain).
public static class RuleSuggestions
{
    public const int MinMails = 3;

    public static async Task<IReadOnlyList<RuleSuggestion>> ListAsync(TidyboxDb db, CancellationToken ct)
    {
        var chosen = await Examples.ByDomainAsync(db, null, ct);
        var rules = (await db.Rules.AsNoTracking().ToListAsync(ct)).Select(CompiledRule.From).ToList();
        return [.. chosen
            .Where(d => d.Value.Count == 1 && d.Value.Values.Single() >= MinMails && !rules.Any(r => r.CoversDomain(d.Key)))
            .Select(d => new RuleSuggestion(d.Key, d.Value.Keys.Single(), d.Value.Values.Single()))
            .OrderByDescending(s => s.Count).ThenBy(s => s.Domain, StringComparer.Ordinal)];
    }
}
