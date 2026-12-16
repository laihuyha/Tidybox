using System.Text.Json;
using Microsoft.Win32;
using Tidybox.Data;

namespace Tidybox.Ai;

public sealed record GateResult(AiRunOutcome Outcome, string? Reason)
{
    public bool Passed => Outcome == AiRunOutcome.GatePassed;
}

// D20: before real mail goes out, and again whenever claude.exe changes, prove the run sees no tool, no MCP server
// and no API key, and that no admin policy can change that.
public static class SafetyGate
{
    public const string SystemPrompt = "Answer with the single word ok.";
    public const string Prompt = "ok?";

    private static readonly string[] PolicyFiles =
    [
        @"C:\Program Files\ClaudeCode\managed-settings.json",
        @"C:\Program Files\ClaudeCode\managed-mcp.json",
    ];

    private const string PolicyKey = @"SOFTWARE\Policies\ClaudeCode";

    public static string? PolicyFound()
    {
        if (PolicyFiles.FirstOrDefault(File.Exists) is { } file) return $"Máy có chính sách quản trị Claude Code ({file}).";
        if (!OperatingSystem.IsWindows()) return null;
        using var machine = Registry.LocalMachine.OpenSubKey(PolicyKey);
        using var user = Registry.CurrentUser.OpenSubKey(PolicyKey);
        return machine is not null || user is not null ? $"Registry có chính sách quản trị Claude Code ({PolicyKey})." : null;
    }

    public static GateResult Check(string streamStdout)
    {
        JsonElement? init = null, result = null;
        foreach (var line in streamStdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Parse(line) is not { ValueKind: JsonValueKind.Object } e) continue;
            var type = Text(e, "type");
            if (type == "system" && Text(e, "subtype") == "init") init = e;
            else if (type == "result") result = e;
        }

        if (result is { } r && r.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True)
        {
            var error = Classifier.ErrorOf(Text(r, "result") ?? "");
            if (error.Outcome is AiRunOutcome.NotLoggedIn or AiRunOutcome.LimitHit) return new GateResult(error.Outcome, error.Error);
        }
        if (init is not { } i) return new GateResult(AiRunOutcome.GateFailed, "Không đọc được sự kiện init của claude.");
        if (!IsEmptyArray(i, "tools")) return new GateResult(AiRunOutcome.GateFailed, "Claude Code vẫn nạp tool.");
        if (!IsEmptyArray(i, "mcp_servers")) return new GateResult(AiRunOutcome.GateFailed, "Claude Code vẫn nạp MCP server.");
        if (Text(i, "apiKeySource") != "none")
            return new GateResult(AiRunOutcome.GateFailed, "Claude Code đang dùng API key thay vì đăng nhập gói.");
        return new GateResult(AiRunOutcome.GatePassed, null);
    }

    private static bool IsEmptyArray(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 0;

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
