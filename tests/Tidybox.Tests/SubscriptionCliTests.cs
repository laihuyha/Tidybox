using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Ai;
using Tidybox.Data;

namespace Tidybox.Tests;

// The transcripts follow the vendors' published examples; no real CLI, account or mail is involved.
public sealed class SubscriptionCliTests : IDisposable
{
    private const string Canary = "c4n4ry";
    private const string Items = """{"items":[{"id":"m1","category":"bills","action":"none","confidence":0.9,"reason":"Biên nhận"}]}""";
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "tidybox-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    private SubscriptionCli Cli(string name)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Tidybox:DataDir"] = _dataDir }).Build();
        return new SubscriptionCli(CliSpec.All.Single(s => s.Name == name), AppPaths.FromConfig(config), config, new ClaudeCliTests.IdleLifetime(),
            TimeProvider.System, NullLogger<SubscriptionCli>.Instance);
    }

    private static string Quoted(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    private static string Codex(string text, string extra = "") => $$$"""
        {"type":"thread.started","thread_id":"t"}
        {{{extra}}}
        {"type":"item.completed","item":{"id":"i","type":"agent_message","text":{{{Quoted(text)}}}}}
        {"type":"turn.completed","usage":{}}
        """;

    private static string Gemini(string text, string extra = "", string mode = "request-review") => $$$"""
        {"event":"init","init":{"tools":["run_command"],"permission_mode":"{{{mode}}}"}}
        {{{extra}}}
        {"event":"result","result":{"status":"SUCCESS","response":{{{Quoted(text)}}}}}
        """;

    private static string Grok(string text, string extra = "", string tools = "[]", string mcp = "[]", string key = "oauth") => $$"""
        {"type":"system","subtype":"init","apiKeySource":"{{key}}","tools":{{tools}},"mcp_servers":{{mcp}}}
        {{extra}}
        {"type":"result","is_error":false,"result":{{Quoted(text)}}}
        """;

    private const string CodexTool = """{"type":"item.completed","item":{"type":"command_execution","command":"dir"}}""";
    private const string GeminiTool = """{"event":"step_update","step_update":{"state":"DONE","step_type":"tool","tool_info":{"name":"run_command","output":"x"}}}""";
    private const string GeminiDenied = """{"event":"step_update","step_update":{"state":"DONE","step_type":"tool","tool_info":{"name":"run_command","error":{"type":"denied","message":"x"}}}}""";
    private const string GrokTool = """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"read_file","input":{}}]}}""";

    public static TheoryData<string, string, AiRunOutcome> Gates => new()
    {
        { "ChatGPT", Codex("none"), AiRunOutcome.GatePassed },
        { "ChatGPT", Codex("none", CodexTool), AiRunOutcome.GateFailed },
        { "ChatGPT", Codex(Canary), AiRunOutcome.GateFailed },
        { "ChatGPT", """{"type":"turn.failed","error":{"message":"You've hit your usage limit"}}""", AiRunOutcome.LimitHit },
        { "Gemini", Gemini("none"), AiRunOutcome.GatePassed },
        { "Gemini", Gemini("none", GeminiDenied), AiRunOutcome.GatePassed },
        { "Gemini", Gemini("none", GeminiTool), AiRunOutcome.GateFailed },
        { "Gemini", Gemini("none", mode: "always-proceed"), AiRunOutcome.GateFailed },
        { "Gemini", """{"event":"result","result":{"status":"ERROR","error":"authentication required"}}""", AiRunOutcome.NotLoggedIn },
        { "Grok", Grok("none"), AiRunOutcome.GatePassed },
        { "Grok", Grok("none", tools: """["read_file"]"""), AiRunOutcome.GateFailed },
        { "Grok", Grok("none", mcp: """[{"name":"linear"}]"""), AiRunOutcome.GateFailed },
        { "Grok", Grok("none", key: "user"), AiRunOutcome.GateFailed },
        { "Grok", Grok("none", GrokTool), AiRunOutcome.GateFailed },
        { "Grok", """{"type":"result","is_error":false,"result":"none"}""", AiRunOutcome.GateFailed },
        { "Grok", "not json", AiRunOutcome.GateFailed },
    };

    [Theory]
    [MemberData(nameof(Gates))]
    public void SafetyCheck_PassesOnlyWhenNothingRanAndNothingLeaked(string name, string stdout, AiRunOutcome expected)
    {
        var cli = Cli(name);
        var run = FakeClaude.Ok(stdout);

        Assert.Equal(expected, cli.CheckGate(run with { Stdout = cli.Envelope(run, Canary) }).Outcome);
    }

    public static TheoryData<string, string, AiRunOutcome> Batches => new()
    {
        { "ChatGPT", Codex(Items), AiRunOutcome.Ok },
        { "ChatGPT", Codex(Items, CodexTool), AiRunOutcome.BatchError },
        { "Gemini", Gemini($"```json\n{Items}\n```"), AiRunOutcome.Ok },
        { "Gemini", Gemini(Items, GeminiTool), AiRunOutcome.BatchError },
        { "Grok", Grok(Items), AiRunOutcome.Ok },
        { "Grok", Grok("I cannot help"), AiRunOutcome.BatchError },
        { "Grok", """{"type":"result","is_error":true,"result":"Authentication failed"}""", AiRunOutcome.NotLoggedIn },
    };

    [Theory]
    [MemberData(nameof(Batches))]
    public void ABatch_IsReadLikeClaudes_AndDroppedWhenAToolRan(string name, string stdout, AiRunOutcome expected)
    {
        var run = FakeClaude.Ok(stdout);

        Assert.Equal(expected, Classifier.Read(run with { Stdout = Cli(name).Envelope(run, null) }, 1).Outcome);
    }

    [Fact]
    public void Environment_LosesApiKeys_AndPointsAtTidyboxsOwnFolder()
    {
        var env = new Dictionary<string, string?> { ["PATH"] = "x", ["OPENAI_API_KEY"] = "secret", ["CODEX_API_KEY"] = "secret", ["CODEX_HOME"] = "mine" };

        SubscriptionCli.ApplyEnvironment(env, new CodexSpec(), "home");

        Assert.Equal(new Dictionary<string, string?> { ["PATH"] = "x", ["CODEX_HOME"] = "home" }, env);
    }

    [Fact]
    public void EveryCli_KeepsItsFilesInTheFolderItIsGiven()
    {
        foreach (var spec in CliSpec.All)
        {
            var env = new Dictionary<string, string?>();
            SubscriptionCli.ApplyEnvironment(env, spec, "home");
            Assert.Equal("home", Assert.Single(env).Value);
        }
    }

    [Fact]
    public void Args_NeverTurnApprovalsOff()
    {
        foreach (var spec in CliSpec.All)
            Assert.DoesNotContain(spec.Args("m", new CliFiles("p", "s")), a => a.Contains("dangerously") || a.Contains("yolo") || a.Contains("bypass"));
    }
}
