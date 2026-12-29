using System.Text.Json;

namespace Tidybox.Ai;

// What one run printed. Tools: the tools and servers the CLI says it loaded, null when it does not say.
public sealed record CliAnswer(string? Text, string? Error, bool UsedTool, IReadOnlyList<string>? Tools = null, bool ApiKey = false);

// The files of one run: its own empty folder, deleted afterwards.
public sealed record CliFiles(string Prompt, string? Schema);

// How to install, sign in to and run one vendor's official CLI with the person's own subscription.
// Flags follow the vendors' docs of 2026-12; a CLI that no longer honours them fails the safety check and gets no mail.
public abstract record CliSpec(string Name, string Tool, string WingetId, string Exe, IReadOnlyList<string> SecretPrefixes)
{
    // Points the CLI at a folder of Tidybox's own for its settings, sign-in and history.
    public abstract string HomeVariable { get; }
    public virtual string? HomeConfig => null;
    // Empty: signed in when auth.json is in the home.
    public virtual IReadOnlyList<string> LoginStatusArgs => [];
    public virtual IReadOnlyList<string> LoginArgs => ["login"];

    public abstract IReadOnlyList<string> Args(string? model, CliFiles files);
    public virtual string Stdin(string prompt) => prompt;
    public abstract CliAnswer Read(string stdout);

    public static readonly IReadOnlyList<CliSpec> All = [new CodexSpec(), new AntigravitySpec(), new GrokSpec()];

    protected static IEnumerable<JsonElement> Lines(string stdout)
    {
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            JsonElement parsed;
            try
            {
                using var doc = JsonDocument.Parse(line);
                parsed = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }
            if (parsed.ValueKind == JsonValueKind.Object) yield return parsed;
        }
    }

    protected static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (var name in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return null;
        return e;
    }

    protected static string? Text(JsonElement e, params string[] path) =>
        Get(e, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    protected static IEnumerable<JsonElement> Items(JsonElement? e) => e is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];
}

// ChatGPT. `codex exec` does not list its tools, so the check rests on switching them off and on the canary.
public sealed record CodexSpec() : CliSpec("ChatGPT", "Codex CLI", "OpenAI.Codex", "codex", ["OPENAI_", "CODEX_"])
{
    private static readonly HashSet<string> Harmless = ["agent_message", "reasoning", "error"];

    public override string HomeVariable => "CODEX_HOME";
    // Read by `codex login`; runs ignore the file and get the same settings as arguments.
    public override string HomeConfig => "cli_auth_credentials_store = \"file\"\nforced_login_method = \"chatgpt\"\n";

    public override IReadOnlyList<string> Args(string? model, CliFiles files)
    {
        List<string> args =
        [
            "exec", "--json", "--skip-git-repo-check", "--ignore-user-config", "--ignore-rules", "--sandbox", "read-only",
            "-c", "cli_auth_credentials_store=file", "-c", "forced_login_method=chatgpt", "-c", "web_search=disabled",
            "-c", "features.shell_tool=false", "-c", "features.multi_agent=false", "-c", "features.apps=false", "-c", "features.plugins=false",
            "-c", "features.memories=false", "-c", "project_doc_max_bytes=0",
        ];
        if (model is not null) args.AddRange(["--model", model]);
        if (files.Schema is not null) args.AddRange(["--output-schema", files.Schema]);
        args.Add("-");
        return args;
    }

    public override CliAnswer Read(string stdout)
    {
        string? text = null, error = null;
        var usedTool = false;
        foreach (var e in Lines(stdout))
        {
            var type = Text(e, "type");
            if (type == "turn.failed") error = Text(e, "error", "message") ?? "turn.failed";
            else if (type == "error") error ??= Text(e, "message") ?? "error";
            else if (type == "turn.completed") error = null;
            else if (type?.StartsWith("item.", StringComparison.Ordinal) == true)
            {
                var item = Text(e, "item", "type");
                if (item is null || !Harmless.Contains(item)) usedTool = true;
                else if (item == "agent_message" && type == "item.completed") text = Text(e, "item", "text");
            }
        }
        return new CliAnswer(text, error, usedTool);
    }
}

// Gemini. Tools stay listed but every action is denied, so the check looks at what ran, not at the list.
public sealed record AntigravitySpec() : CliSpec("Gemini", "Antigravity CLI", "Google.AntigravityCLI", "agy", ["GEMINI_", "GOOGLE_", "AGY_"])
{
    private const string Settings =
        """{"agentMode":"","modelProvider":"","toolPermission":"request-review","permissions":{"allow":[],"deny":["command(*)","read_file(*)","write_file(*)","read_url(*)","execute_url(*)","download_url(*)","mcp(*)"]}}""";

    // The CLI has no setting for its folder (~/.gemini), only the user folder it starts from. The sign-in stays in Windows' own store.
    public override string HomeVariable => OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";
    public override IReadOnlyList<string> LoginStatusArgs => ["login", "--status"];

    public override IReadOnlyList<string> Args(string? model, CliFiles files)
    {
        List<string> args = ["--input-format", "stream-json", "--output-format", "stream-json", "--sandbox", "--settings", Settings];
        if (model is not null) args.AddRange(["--model", model]);
        if (files.Schema is not null) args.AddRange(["--json-schema", files.Schema]);
        return args;
    }

    public override string Stdin(string prompt) => JsonSerializer.Serialize(new { @event = "user", message = new { content = prompt } }) + "\n";

    public override CliAnswer Read(string stdout)
    {
        string? text = null, error = null;
        var (usedTool, sawInit) = (false, false);
        foreach (var e in Lines(stdout))
        {
            switch (Text(e, "event"))
            {
                case "init":
                    sawInit = Text(e, "init", "permission_mode") is not (null or "always-proceed");
                    break;
                case "step_update":
                    var denied = Get(e, "step_update", "tool_info", "error") is { ValueKind: JsonValueKind.Object };
                    var tool = Text(e, "step_update", "step_type") == "tool" && Text(e, "step_update", "state") == "DONE";
                    if (Get(e, "step_update", "subagent_info") is not null || (tool && !denied)) usedTool = true;
                    break;
                case "result":
                    text = Get(e, "result", "structured_output") is { ValueKind: JsonValueKind.Object } output ? output.GetRawText() : Text(e, "result", "response");
                    if (Text(e, "result", "status") != "SUCCESS") error = Text(e, "result", "error") ?? Text(e, "result", "status") ?? "no status";
                    break;
            }
        }
        if (!sawInit && error is null && text is not null) error = "Không đọc được sự kiện init của Antigravity CLI.";
        return new CliAnswer(text, error, usedTool);
    }
}

// Grok. Its Claude-style stream names every tool and MCP server it loaded.
public sealed record GrokSpec() : CliSpec("Grok", "Grok Build CLI", "xAI.GrokBuild", "grok", ["XAI_", "GROK_"])
{
    public override string HomeVariable => "GROK_HOME";
    // Without this Grok also loads the skills, rules, hooks and MCP servers of Claude Code and Cursor on this machine.
    public override string HomeConfig =>
        "[cli]\nauto_update = false\n\n[memory]\nenabled = false\n\n" + string.Join("\n", new[] { "claude", "cursor", "codex" }.Select(v =>
            $"[compat.{v}]\nskills = false\nrules = false\nagents = false\nmcps = false\nhooks = false\nsessions = false\n"));

    public override IReadOnlyList<string> Args(string? model, CliFiles files)
    {
        List<string> args =
        [
            "--prompt-file", files.Prompt, "--verbatim", "--output-format", "streaming-messages-json", "--tools", "",
            "--disallowed-tools", "Agent,search_tool,use_tool", "--disable-web-search", "--no-subagents", "--no-plan", "--no-auto-update", "--max-turns", "1",
        ];
        if (model is not null) args.AddRange(["--model", model]);
        return args;
    }

    // Grok does not read stdin into the prompt.
    public override string Stdin(string prompt) => "";

    public override CliAnswer Read(string stdout)
    {
        string? text = null, error = null;
        List<string>? tools = null;
        var (usedTool, apiKey) = (false, false);
        foreach (var e in Lines(stdout))
        {
            switch (Text(e, "type"))
            {
                case "system" when Text(e, "subtype") == "init":
                    // A list that is missing must not read as an empty one.
                    tools = Get(e, "tools") is { ValueKind: JsonValueKind.Array } list && Get(e, "mcp_servers") is { ValueKind: JsonValueKind.Array } servers
                        ? [.. Items(list).Select(t => t.ToString()), .. Items(servers).Select(s => Text(s, "name") ?? "MCP")]
                        : ["?"];
                    apiKey = Text(e, "apiKeySource") != "oauth";
                    break;
                case "assistant":
                    if (Items(Get(e, "message", "content")).Any(c => Text(c, "type") is not ("text" or "thinking"))) usedTool = true;
                    break;
                case "result":
                    text = Text(e, "result");
                    if (Get(e, "is_error") is not { ValueKind: JsonValueKind.False }) error = text ?? Items(Get(e, "errors")).FirstOrDefault().ToString();
                    break;
            }
        }
        if (text is not null && error is null && tools is null) error = "Không đọc được sự kiện init của Grok Build CLI.";
        return new CliAnswer(text, error, usedTool, tools, apiKey);
    }
}
