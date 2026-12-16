using System.Globalization;
using System.Text;
using Tidybox.Data;

namespace Tidybox.Rules;

public static class Categories
{
    public const string Root = "Hub";
    public const string Important = "Quan trọng", Work = "Công việc", Bills = "Hoá đơn", Subscriptions = "Thuê bao",
        Orders = "Đơn hàng", Newsletters = "Bản tin", Promotions = "Quảng cáo", Junk = "Rác", Security = "Bảo mật",
        Social = "Mạng xã hội", Other = "Khác";
    public const string Banks = "Ngân hàng";

    public static readonly string[] All =
        [Important, Work, Bills, Subscriptions, Orders, Newsletters, Promotions, Junk, Security, Social, Other];

    public static readonly string[] Payment = [Bills, Subscriptions, Orders];

    public static bool IsKnown(string? category) => category is not null && All.Contains(category);

    // "Hub/Hoá đơn/EVN" -> "Hoá đơn"; null for anything that is not a category label, such as "Hub/!Claude-Login".
    public static string? Of(string? labelName)
    {
        var parts = labelName?.Split('/');
        if (parts is not { Length: >= 2 } || !Same(parts[0], Root)) return null;
        return All.FirstOrDefault(c => Same(c, parts[1]));
    }

    public static string LabelPath(string category, string? fromDomain, bool dmarcPass, IReadOnlyDictionary<string, ServiceDomain> services)
    {
        if (category == Other) return $"{Root}/{Other}";
        // D13: an unknown sender, or one claiming a known service without passing DMARC, goes to "Khác".
        var service = dmarcPass ? Find(fromDomain, services) : null;
        if (service is null) return $"{Root}/{category}/{Other}";
        return service.IsBank ? $"{Root}/{category}/{Banks}/{service.Name}" : $"{Root}/{category}/{service.Name}";
    }

    public static ServiceDomain? Find(string? domain, IReadOnlyDictionary<string, ServiceDomain> services)
    {
        for (var d = domain; d is not null && d.Contains('.'); d = d[(d.IndexOf('.') + 1)..])
            if (services.TryGetValue(d, out var service)) return service;
        return null;
    }

    // Lower case without diacritics, so "Hóa đơn", "Hoá đơn" and "hoa don" compare equal.
    public static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            folded.Append(c is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(c));
        }
        return folded.ToString();
    }

    public static bool SameLabel(string? a, string? b) => a is not null && b is not null && Same(a, b);

    private static bool Same(string a, string b) =>
        string.Equals(a.Normalize(NormalizationForm.FormC), b.Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase);
}
