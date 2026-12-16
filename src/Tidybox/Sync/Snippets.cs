using System.Net;
using System.Text.RegularExpressions;

namespace Tidybox.Sync;

public static partial class Snippets
{
    public const int MaxLength = 300;
    public const string Mask = "•••";

    // D17: Gmail sends the snippet HTML-escaped. A standalone run of 4-8 digits is masked, so one-time codes are never stored;
    // digits that are part of a word or an address ("someone1111@example.com") are not a code and stay.
    public static string Clean(string? snippet)
    {
        if (string.IsNullOrWhiteSpace(snippet)) return "";
        var text = Codes().Replace(WebUtility.HtmlDecode(snippet).Trim(), Mask);
        return text.Length > MaxLength ? text[..MaxLength] : text;
    }

    [GeneratedRegex(@"(?<![\p{L}\d_.@])\d{4,8}(?![\p{L}\d_@])")]
    private static partial Regex Codes();
}
