using Tidybox.Sync;

namespace Tidybox.Tests;

public class ClaudeLoginRuleTests
{
    private const string Domain = "mail.example";
    private const string From = "Claude <no-reply@mail.example>";
    private const string GmailPass = """
        mx.google.com;
               dkim=pass header.i=@mail.example header.s=s1 header.b=AbC1;
               spf=pass (google.com: domain of bounce@mail.example designates 192.0.2.1 as permitted sender) smtp.mailfrom=bounce@mail.example;
               dmarc=pass (p=REJECT sp=REJECT dis=NONE) header.from=mail.example
        """;
    private const string GmailFail = "mx.google.com; spf=softfail smtp.mailfrom=x@evil.example; dmarc=fail (p=REJECT) header.from=mail.example";

    private static MessageHeader[] Message(string subject, string from, params string[] authResults) =>
        [new("Subject", subject), new("From", from), .. authResults.Select(a => new MessageHeader("Authentication-Results", a))];

    [Fact]
    public void GenuineMessage_IsVerified() =>
        Assert.Equal(ClaudeLoginVerdict.Verified, ClaudeLoginRule.Check(Message(ClaudeLoginRule.Subject, From, GmailPass), Domain));

    [Fact]
    public void SubjectIsTrimmed() =>
        Assert.Equal(ClaudeLoginVerdict.Verified, ClaudeLoginRule.Check(Message("  Your secure link to Claude is here \t", From, GmailPass), Domain));

    [Fact]
    public void DomainsCompareIgnoringCase() =>
        Assert.Equal(ClaudeLoginVerdict.Verified, ClaudeLoginRule.Check(
            Message(ClaudeLoginRule.Subject, "<No-Reply@Mail.Example>", GmailPass.Replace("header.from=mail.example", "header.from=MAIL.EXAMPLE")), Domain));

    [Fact]
    public void SubjectWithSendTime_IsVerified() =>
        Assert.Equal(ClaudeLoginVerdict.Verified, ClaudeLoginRule.Check(Message("Your secure link to Claude is here | 2026-12-09 14:00:13", From, GmailPass), Domain));

    [Theory]
    [InlineData("Your secure link to Claude is here | soon")]
    [InlineData("Your secure link to Claude is here!")]
    [InlineData("your secure link to claude is here")]
    [InlineData("Fwd: Your secure link to Claude is here")]
    public void OtherSubject_IsNotMatched(string subject) =>
        Assert.Equal(ClaudeLoginVerdict.NotMatched, ClaudeLoginRule.Check(Message(subject, From, GmailPass), Domain));

    [Fact]
    public void MissingSubject_IsNotMatched() =>
        Assert.Equal(ClaudeLoginVerdict.NotMatched, ClaudeLoginRule.Check([new("From", From), new("Authentication-Results", GmailPass)], Domain));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void RuleIsOffWithoutConfiguredDomain(string? domain) =>
        Assert.Equal(ClaudeLoginVerdict.NotMatched, ClaudeLoginRule.Check(Message(ClaudeLoginRule.Subject, From, GmailPass), domain));

    [Fact]
    public void DmarcFail_IsUnverified() =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(Message(ClaudeLoginRule.Subject, From, GmailFail), Domain));

    [Fact]
    public void NoAuthenticationResults_IsUnverified() =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(Message(ClaudeLoginRule.Subject, From), Domain));

    [Fact]
    public void PassingHeaderInjectedBelowGmails_IsIgnored() =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(Message(ClaudeLoginRule.Subject, From, GmailFail, GmailPass), Domain));

    [Fact]
    public void TopHeaderNotFromGmail_IsUnverified() =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(
            Message(ClaudeLoginRule.Subject, From, GmailPass.Replace("mx.google.com;", "relay.evil.example;"), GmailPass), Domain));

    [Theory]
    [InlineData("other.example")]
    [InlineData("mail.example.evil.example")]
    [InlineData("evilmail.example")]
    public void DmarcPassForAnotherDomain_IsUnverified(string dmarcDomain) =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(
            Message(ClaudeLoginRule.Subject, From, GmailPass.Replace("header.from=mail.example", $"header.from={dmarcDomain}")), Domain));

    [Theory]
    [InlineData("Claude <no-reply@other.example>")]
    [InlineData("\"no-reply@mail.example\" <attacker@evil.example>")]
    [InlineData("not-an-address")]
    public void FromHeaderOutsideDomain_IsUnverified(string from) =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(Message(ClaudeLoginRule.Subject, from, GmailPass), Domain));

    [Fact]
    public void TwoDmarcResults_IsUnverified() =>
        Assert.Equal(ClaudeLoginVerdict.Unverified, ClaudeLoginRule.Check(
            Message(ClaudeLoginRule.Subject, From, "mx.google.com; dmarc=pass header.from=mail.example; dmarc=fail header.from=mail.example"), Domain));

    [Theory]
    [InlineData(ClaudeLoginVerdict.Verified, false, LabelChange.Add)]
    [InlineData(ClaudeLoginVerdict.Verified, true, LabelChange.None)]
    [InlineData(ClaudeLoginVerdict.Unverified, true, LabelChange.Remove)]
    [InlineData(ClaudeLoginVerdict.Unverified, false, LabelChange.None)]
    [InlineData(ClaudeLoginVerdict.NotMatched, true, LabelChange.None)]
    [InlineData(ClaudeLoginVerdict.NotMatched, false, LabelChange.None)]
    public void ChangeFor(ClaudeLoginVerdict verdict, bool hasLabel, LabelChange expected) =>
        Assert.Equal(expected, ClaudeLoginRule.ChangeFor(verdict, hasLabel));
}
