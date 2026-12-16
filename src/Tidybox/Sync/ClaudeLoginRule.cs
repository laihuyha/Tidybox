using System.Text.RegularExpressions;

namespace Tidybox.Sync;

public enum ClaudeLoginVerdict { NotMatched, Verified, Unverified }

public enum LabelChange { None, Add, Remove }

public sealed record AuthenticationFacts(string? FromDomain, string? AuthServId, string? Dmarc, string? DmarcHeaderFrom, int DmarcResultCount);

public sealed record ClaudeLoginOptions(string? FromDomain, string LabelName)
{
    public const string DefaultLabel = "Hub/!Claude-Login";

    public bool Enabled => !string.IsNullOrWhiteSpace(FromDomain);

    public static ClaudeLoginOptions FromConfig(IConfiguration config) => new(
        config["PriorityRules:ClaudeLogin:FromDomain"]?.Trim(),
        config["PriorityRules:ClaudeLogin:Label"] is { Length: > 0 } label ? label.Trim() : DefaultLabel);
}

public static partial class ClaudeLoginRule
{
    public const string Subject = "Your secure link to Claude is here";
    private const string GmailAuthServId = "mx.google.com";

    public static ClaudeLoginVerdict Check(IReadOnlyList<MessageHeader> headers, string? expectedDomain)
    {
        // No configured domain = rule off. Treating it as "unverified" would strip the filter's label from real mail.
        if (string.IsNullOrWhiteSpace(expectedDomain) || !SubjectMatches(headers)) return ClaudeLoginVerdict.NotMatched;
        return IsAuthentic(Inspect(headers), expectedDomain.Trim()) ? ClaudeLoginVerdict.Verified : ClaudeLoginVerdict.Unverified;
    }

    public static LabelChange ChangeFor(ClaudeLoginVerdict verdict, bool hasLabel) => (verdict, hasLabel) switch
    {
        (ClaudeLoginVerdict.Verified, false) => LabelChange.Add,
        (ClaudeLoginVerdict.Unverified, true) => LabelChange.Remove,
        _ => LabelChange.None,
    };

    // Anthropic appends the send time: "Your secure link to Claude is here | 2026-12-09 14:00:13".
    public static bool SubjectMatches(IReadOnlyList<MessageHeader> headers) => SubjectMatches(First(headers, "Subject"));

    public static bool SubjectMatches(string? subject) => subject is not null && SubjectPattern().IsMatch(subject.Trim());

    public static AuthenticationFacts Inspect(IReadOnlyList<MessageHeader> headers)
    {
        var fromDomain = DomainOf(First(headers, "From"));
        // Gmail prepends its own Authentication-Results; any further ones come from the sender and can be forged.
        var top = First(headers, "Authentication-Results");
        if (top is null) return new AuthenticationFacts(fromDomain, null, null, null, 0);

        var parts = Comment().Replace(top, " ").Split(';', StringSplitOptions.TrimEntries);
        var authServId = parts[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var dmarc = parts.Skip(1).Where(p => p.StartsWith("dmarc=", StringComparison.OrdinalIgnoreCase)).ToList();
        if (dmarc.Count != 1) return new AuthenticationFacts(fromDomain, authServId, null, null, dmarc.Count);

        var tokens = dmarc[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var headerFrom = tokens.Skip(1).FirstOrDefault(t => t.StartsWith("header.from=", StringComparison.OrdinalIgnoreCase));
        return new AuthenticationFacts(fromDomain, authServId, tokens[0]["dmarc=".Length..], headerFrom?["header.from=".Length..], 1);
    }

    private static bool IsAuthentic(AuthenticationFacts facts, string domain) =>
        string.Equals(facts.AuthServId, GmailAuthServId, StringComparison.OrdinalIgnoreCase)
        && facts.DmarcResultCount == 1
        && string.Equals(facts.Dmarc, "pass", StringComparison.OrdinalIgnoreCase)
        && string.Equals(facts.DmarcHeaderFrom, domain, StringComparison.OrdinalIgnoreCase)
        && string.Equals(facts.FromDomain, domain, StringComparison.OrdinalIgnoreCase);

    private static string? First(IReadOnlyList<MessageHeader> headers, string name) =>
        headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string? DomainOf(string? from)
    {
        if (from is null) return null;
        var open = from.LastIndexOf('<');
        var close = open >= 0 ? from.IndexOf('>', open) : -1;
        var address = open < 0 ? from.Trim() : close > open ? from[(open + 1)..close] : from[(open + 1)..];
        if (address.Contains(',')) return null;
        var at = address.LastIndexOf('@');
        return at > 0 && at < address.Length - 1 ? address[(at + 1)..].Trim() : null;
    }

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex Comment();

    [GeneratedRegex(@"^Your secure link to Claude is here(?: \| \d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})?\z")]
    private static partial Regex SubjectPattern();
}
