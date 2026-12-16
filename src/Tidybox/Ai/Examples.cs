using Microsoft.EntityFrameworkCore;
using Tidybox.Data;

namespace Tidybox.Ai;

// D23: what the person filed by hand (review screen, a move in Gmail), counted per sender domain. Counts only, never another mail's subject.
public static class Examples
{
    // Anyone can sign up there: one person's mail on such a domain says nothing about the next sender on it.
    public static readonly string[] SharedDomains =
    [
        "gmail.com", "googlemail.com", "yahoo.com", "yahoo.com.vn", "outlook.com", "hotmail.com", "live.com", "msn.com",
        "icloud.com", "me.com", "aol.com", "proton.me", "protonmail.com", "zoho.com", "gmx.com", "mail.ru", "yandex.com", "qq.com",
    ];

    public static async Task<Dictionary<string, Dictionary<string, int>>> ByDomainAsync(TidyboxDb db, string[]? domains, CancellationToken ct)
    {
        var messages = db.Messages.Where(m => m.FromDomain != null && !EF.Parameter(SharedDomains).Contains(m.FromDomain));
        if (domains is not null) messages = messages.Where(m => EF.Parameter(domains).Contains(m.FromDomain!));
        var rows = await db.Classifications.AsNoTracking()
            .Where(c => c.Source == ClassificationSource.User && c.Category != null)
            .Join(messages, c => c.MessageId, m => m.Id, (c, m) => new { Domain = m.FromDomain!, Category = c.Category! })
            .GroupBy(r => new { r.Domain, r.Category })
            .Select(g => new { g.Key.Domain, g.Key.Category, Count = g.Count() })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Domain).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Category, r => r.Count));
    }
}
