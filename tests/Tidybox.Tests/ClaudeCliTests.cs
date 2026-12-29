using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Tidybox.Ai;

namespace Tidybox.Tests;

public sealed class ClaudeCliTests : IDisposable
{
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "tidybox-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    [Fact]
    public void BuildArgs_DisablesToolsMcpAndSessions()
    {
        var args = ClaudeCli.BuildArgs("haiku", "sys", "{}", streamEvents: false);

        Assert.Equal("", args[args.ToList().IndexOf("--tools") + 1]);
        Assert.Equal("mcp__*", args[args.ToList().IndexOf("--disallowedTools") + 1]);
        Assert.Equal("user", args[args.ToList().IndexOf("--setting-sources") + 1]);
        Assert.Equal("{}", args[args.ToList().IndexOf("--json-schema") + 1]);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Contains("--no-session-persistence", args);
        Assert.Contains("--disable-slash-commands", args);
        Assert.DoesNotContain(args, a => a.Contains("dangerously", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildArgs_StreamModeUsesVerboseStreamJson()
    {
        var args = ClaudeCli.BuildArgs("haiku", "sys", jsonSchema: null, streamEvents: true);

        Assert.Equal("stream-json", args[args.ToList().IndexOf("--output-format") + 1]);
        Assert.Contains("--verbose", args);
        Assert.DoesNotContain("--json-schema", args);
    }

    [Fact]
    public void ApplyEnvironment_DropsApiKeysAndParentSessionVars()
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = @"C:\bin",
            ["ANTHROPIC_API_KEY"] = "secret",
            ["anthropic_base_url"] = "https://proxy.example",
            ["CLAUDECODE"] = "1",
            ["CLAUDE_CODE_USE_BEDROCK"] = "1",
            ["CLAUDE_CODE_OAUTH_TOKEN"] = "token",
            ["CLAUDE_CODE_GIT_BASH_PATH"] = @"C:\Git\bin\bash.exe",
            ["CLAUDE_CONFIG_DIR"] = @"C:\Users\me\.claude",
        };

        ClaudeCli.ApplyEnvironment(env, @"C:\data\claude-config");

        Assert.Equal(
            ["CLAUDE_CODE_DISABLE_AUTO_MEMORY", "CLAUDE_CODE_GIT_BASH_PATH", "CLAUDE_CONFIG_DIR", "DISABLE_AUTOUPDATER", "PATH"],
            env.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(@"C:\data\claude-config", env["CLAUDE_CONFIG_DIR"]);
    }

    [Fact]
    public void ExecutablePath_RejectsCmdShim()
    {
        Directory.CreateDirectory(_dataDir);
        var shim = Path.Combine(_dataDir, "claude.cmd");
        File.WriteAllText(shim, "@echo off");

        Assert.Null(CreateCli(shim, timeoutSeconds: 5).ExecutablePath);
    }

    [Fact]
    public void ResolveExecutable_OnLinux_TakesTheBareBinary()
    {
        Directory.CreateDirectory(_dataDir);
        var binary = Path.Combine(_dataDir, "claude");
        File.WriteAllText(binary, "");

        Assert.Equal(binary, ClaudeCli.ResolveExecutable(binary, onWindows: false));
        Assert.Null(ClaudeCli.ResolveExecutable(binary, onWindows: true));
    }

    [Fact]
    public void ResolveExecutable_MissingFile_IsNull()
    {
        Assert.Null(ClaudeCli.ResolveExecutable(Path.Combine(_dataDir, "claude"), onWindows: false));
    }

    [Fact]
    public async Task RunAsync_RoundTripsLargeStdin()
    {
        var payload = new string('x', 200_000);
        var cli = CreateCli(PowerShell, timeoutSeconds: 60);

        var result = await cli.RunAsync(["-NoProfile", "-NonInteractive", "-Command", "[Console]::In.ReadToEnd()"], payload, CancellationToken.None);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(payload, result.Stdout.TrimEnd());
    }

    [Fact]
    public async Task RunAsync_KillsChildThatNeverReadsStdin()
    {
        var cli = CreateCli(PowerShell, timeoutSeconds: 3);

        var result = await cli.RunAsync(["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 60"], new string('x', 200_000), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.InRange(result.DurationMs, 2_500, 20_000);
    }

    private ClaudeCli CreateCli(string exe, int timeoutSeconds)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Tidybox:DataDir"] = _dataDir,
            ["Ai:ClaudePath"] = exe,
            ["Ai:TimeoutSeconds"] = timeoutSeconds.ToString(),
        }).Build();
        return new ClaudeCli(AppPaths.FromConfig(config), config, new IdleLifetime(), TimeProvider.System, NullLogger<ClaudeCli>.Instance);
    }

    internal sealed class IdleLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
