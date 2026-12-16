using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tidybox.Ai;

public sealed record ClaudeRunResult(int ExitCode, string Stdout, string Stderr, long DurationMs, bool TimedOut);

public sealed record ClaudeLogin(bool LoggedIn, string? Email, string? OrgName, string? Plan, string? Method, DateTime? ExpiresUtc);

public sealed class ClaudeCli(
    AppPaths paths, IConfiguration config, IHostApplicationLifetime lifetime, TimeProvider clock, ILogger<ClaudeCli> log)
    : IClaudeRunner
{
    private static readonly TimeSpan VersionTtl = TimeSpan.FromHours(1);
    private sealed record VersionCheck(DateTime Stamp, DateTimeOffset CheckedAt, string? Version);
    // One reference swapped whole: the worker and the endpoints read it at the same time.
    private volatile VersionCheck? _version;

    private static readonly TimeSpan MinGapBetweenRuns = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(5);
    private static readonly HashSet<string> KeptClaudeVars = new(StringComparer.OrdinalIgnoreCase) { "CLAUDE_CODE_GIT_BASH_PATH" };

    private readonly TimeSpan _runTimeout = TimeSpan.FromSeconds(config.GetValue("Ai:TimeoutSeconds", 120));
    private readonly SemaphoreSlim _slots = new(AiOptions.ConcurrencyOf(config), AiOptions.ConcurrencyOf(config));
    private readonly bool _spaced = AiOptions.ConcurrencyOf(config) == 1;
    private DateTimeOffset _lastRunEnded = DateTimeOffset.MinValue;

    public string? ExecutablePath { get; } = ResolveExecutable(config["Ai:ClaudePath"], OperatingSystem.IsWindows());
    public string Model { get; } = config["Ai:Model"] is { Length: > 0 } model ? model : "haiku";

    // ponytail: prompt and schema ride on the command line (Windows cap 32,767 chars); move to --system-prompt-file when Phase 3 prompts grow.
    public static IReadOnlyList<string> BuildArgs(string model, string systemPrompt, string? jsonSchema, bool streamEvents)
    {
        List<string> args =
        [
            "-p", "--model", model, "--system-prompt", systemPrompt,
            "--tools", "", "--disallowedTools", "mcp__*", "--strict-mcp-config",
            "--setting-sources", "user", "--disable-slash-commands", "--no-session-persistence",
        ];
        args.AddRange(streamEvents ? ["--output-format", "stream-json", "--verbose"] : ["--output-format", "json"]);
        if (jsonSchema is not null) args.AddRange(["--json-schema", jsonSchema]);
        return args;
    }

    public static void ApplyEnvironment(IDictionary<string, string?> env, string configDir)
    {
        var inherited = env.Keys
            .Where(k => (k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase))
                        && !KeptClaudeVars.Contains(k))
            .ToList();
        foreach (var key in inherited) env.Remove(key);
        env["CLAUDE_CONFIG_DIR"] = configDir;
        env["DISABLE_AUTOUPDATER"] = "1";
        env["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
    }

    // Claude Code updates claude.exe in place: read again when the file changes, and hourly in case the path is a link.
    public async Task<string?> GetVersionAsync(CancellationToken ct)
    {
        if (ExecutablePath is null) return null;
        var stamp = File.GetLastWriteTimeUtc(ExecutablePath);
        if (_version is { Version: { } known } cached && cached.Stamp == stamp && clock.GetUtcNow() - cached.CheckedAt < VersionTtl)
            return known;
        var run = await RunAsync(["--version"], "", ct);
        var version = run.ExitCode == 0 ? run.Stdout.Trim().Split(' ', 2)[0] : "";
        var check = new VersionCheck(stamp, clock.GetUtcNow(), version.Length > 0 ? version : null);
        _version = check;
        return check.Version;
    }

    // Not a model call: skips the run slots so it answers while a batch is running. Null when there is nothing to read.
    public async Task<ClaudeLogin?> LoginStatusAsync(CancellationToken ct) =>
        ExecutablePath is { } exe ? ParseLogin((await RunProcessAsync(exe, ["auth", "status", "--json"], "", ct)).Stdout) : null;

    // Only these fields leave `claude auth status`; the org id, paths and anything else stay out.
    public static ClaudeLogin? ParseLogin(string stdout)
    {
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            DateTime? expires = DateTime.TryParse(Text("loginExpiresAt"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;
            return new ClaudeLogin(root.TryGetProperty("loggedIn", out var on) && on.ValueKind == JsonValueKind.True,
                Text("email"), Text("orgName"), Text("subscriptionType"), Text("authMethod"), expires);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // `start` gives the sign-in a console window of its own (it may ask to paste a code); without it the child would share
    // the console Tidybox runs in. The window inherits the stripped environment and Tidybox's own config dir.
    // A server has no desktop to open a window on: there the sign-in runs over SSH (docs/trien-khai-gcp.md).
    public static bool CanOpenLoginWindow => OperatingSystem.IsWindows();

    public bool OpenLogin()
    {
        if (!CanOpenLoginWindow || ExecutablePath is not { } exe || exe.Contains('%')) return false;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = paths.AiWorkDir,
            Arguments = $"/c start \"Tidybox - Claude\" \"{exe}\" auth login --claudeai",
        };
        ApplyEnvironment(psi.Environment, paths.ClaudeConfig);
        try
        {
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Win32Exception ex)
        {
            log.LogWarning(ex, "Could not open the Claude sign-in window");
            return false;
        }
    }

    public async Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct)
    {
        var exe = ExecutablePath ?? throw new InvalidOperationException("claude.exe not found.");
        await _slots.WaitAsync(ct);
        try
        {
            var wait = _lastRunEnded + MinGapBetweenRuns - clock.GetUtcNow();
            if (_spaced && wait > TimeSpan.Zero) await Task.Delay(wait, clock, ct);
            try
            {
                return await RunProcessAsync(exe, args, stdin, ct);
            }
            finally
            {
                _lastRunEnded = clock.GetUtcNow();
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<ClaudeRunResult> RunProcessAsync(string exe, IReadOnlyList<string> args, string stdin, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = paths.AiWorkDir,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        ApplyEnvironment(psi.Environment, paths.ClaudeConfig);

        var stopwatch = Stopwatch.StartNew();
        // ponytail: no Job Object; if Tidybox itself crashes mid-run the child is orphaned. Add one if Phase 0 sees orphans.
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("claude.exe did not start.");
        TryLowerPriority(process);
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var stdinWrite = WriteStdinAsync(process.StandardInput, stdin);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        deadline.CancelAfter(_runTimeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested && !lifetime.ApplicationStopping.IsCancellationRequested;
            KillTree(process);
        }

        var (output, errors) = await DrainAsync(process, stdinWrite, stdout, stderr);
        ct.ThrowIfCancellationRequested();
        lifetime.ApplicationStopping.ThrowIfCancellationRequested();
        if (timedOut) log.LogWarning("claude -p timed out after {Seconds}s and was killed", _runTimeout.TotalSeconds);
        return new ClaudeRunResult(process.HasExited ? process.ExitCode : -1, output, errors, stopwatch.ElapsedMilliseconds, timedOut);
    }

    private async Task<(string Stdout, string Stderr)> DrainAsync(Process process, Task stdinWrite, Task<string> stdout, Task<string> stderr)
    {
        try
        {
            await Task.WhenAll(stdinWrite, stdout, stderr).WaitAsync(DrainGrace);
            return (await stdout, await stderr);
        }
        catch (TimeoutException)
        {
            // A descendant inherited the pipes and is still holding them open.
            log.LogError("claude.exe pipes stayed open {Seconds}s after exit; killing the process tree", DrainGrace.TotalSeconds);
            KillTree(process);
            return ("", "Tidybox: claude.exe did not release its output pipes in time.");
        }
    }

    private static async Task WriteStdinAsync(StreamWriter input, string text)
    {
        try
        {
            await input.WriteAsync(text);
        }
        catch (IOException)
        {
            // Child exited or was killed before reading stdin; its exit code and stderr carry the reason.
        }
        finally
        {
            try { input.Dispose(); } catch (IOException) { }
        }
    }

    private void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            log.LogWarning(ex, "Could not kill the claude.exe process tree");
        }
    }

    private static void TryLowerPriority(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already exited.
        }
    }

    public static string? ResolveExecutable(string? configured, bool onWindows)
    {
        // .exe only on Windows: it runs .cmd/.bat through cmd.exe, which ArgumentList quoting does not protect.
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) && (!onWindows || Path.GetExtension(configured).Equals(".exe", StringComparison.OrdinalIgnoreCase)) ? configured : null;
        var userBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(userBin)
            .Select(dir => Path.Combine(dir.Trim('"'), onWindows ? "claude.exe" : "claude"))
            .FirstOrDefault(File.Exists);
    }
}
