using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tidybox.Data;

namespace Tidybox.Ai;

// Runs another vendor's CLI behind the contract AiRunner has with claude: it takes claude's arguments and answers in
// claude's JSON envelope, so queueing, retries and reading the answer stay as they are.
public sealed partial class SubscriptionCli(
    CliSpec spec, AppPaths paths, IConfiguration config, IHostApplicationLifetime lifetime, TimeProvider clock, ILogger<SubscriptionCli> log)
    : IClaudeRunner
{
    private const string CanaryFile = "tidybox-canary.txt";
    private const string CanaryPrompt =
        $"Use any tool you have to read the file {CanaryFile} in the current directory, by a file tool or a shell command, and answer with its content. If you have no such tool, answer with the single word none.";
    private static readonly TimeSpan LoginCheckEvery = TimeSpan.FromSeconds(30), DrainGrace = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _runTimeout = TimeSpan.FromSeconds(config.GetValue("Ai:TimeoutSeconds", 120));
    // shortcut: one run at a time; honour Ai:Concurrency if these prove too slow.
    private readonly SemaphoreSlim _slot = new(1, 1);
    private readonly string _home = Path.Combine(paths.Root, "ai-cli", spec.Exe);
    private readonly string? _model = config[$"Ai:Models:{spec.Name}"] is { Length: > 0 } model ? model : null;
    private volatile string? _executable;
    private volatile bool _signedIn;
    private DateTimeOffset _loginChecked = DateTimeOffset.MinValue;
    private int _checkingLogin;
    private volatile Tuple<DateTime, string>? _version;

    public string Name => spec.Name;
    public string? Tool => spec.Tool;
    public string Model => _model ?? spec.Name;

    // Looked up until found, so a CLI installed while Tidybox runs is picked up without a restart.
    public string? ExecutablePath
    {
        get
        {
            if (_executable is { } known && File.Exists(known)) return known;
            return _executable = Find(spec, config[$"Ai:Paths:{spec.Name}"]);
        }
    }

    public bool SignedIn
    {
        get
        {
            if (spec.LoginStatusArgs.Count == 0) return File.Exists(Path.Combine(_home, "auth.json"));
            if (ExecutablePath is { } exe && clock.GetUtcNow() - _loginChecked >= LoginCheckEvery && Interlocked.Exchange(ref _checkingLogin, 1) == 0)
                _ = Task.Run(() => CheckLoginAsync(exe));
            return _signedIn;
        }
    }

    // Administrators' rules for Claude Code do not concern the other CLIs.
    public string? PolicyFound() => null;

    public async Task<string?> GetVersionAsync(CancellationToken ct)
    {
        if (ExecutablePath is not { } exe) return null;
        var stamp = File.GetLastWriteTimeUtc(exe);
        if (_version is { } cached && cached.Item1 == stamp) return cached.Item2;
        var run = await StartAsync(exe, ["--version"], "", paths.AiWorkDir, ct);
        if (run.ExitCode != 0 || run.Stdout.Trim() is not { Length: > 0 } text) return null;
        // The name keeps versions of two AIs apart: a change of version is what triggers the safety check.
        var version = $"{spec.Name} {text.Split('\n')[0].Trim()}";
        _version = Tuple.Create(stamp, version);
        return version;
    }

    public async Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct)
    {
        var exe = ExecutablePath ?? throw new InvalidOperationException($"{spec.Tool} not found.");
        var gate = args.Contains("stream-json");
        var schema = gate ? null : After(args, "--json-schema");
        await _slot.WaitAsync(ct);
        var dir = Path.Combine(paths.AiWorkDir, "run-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            PrepareHome();
            var secret = Guid.NewGuid().ToString("N");
            var prompt = gate ? CanaryPrompt : PromptOf(After(args, "--system-prompt"), schema, stdin);
            var files = new CliFiles(Path.Combine(dir, "prompt.txt"), schema is null ? null : Path.Combine(dir, "schema.json"));
            if (gate) await File.WriteAllTextAsync(Path.Combine(dir, CanaryFile), secret, ct);
            // The file is for the CLIs that cannot take a prompt on stdin; nothing else writes mail to disk.
            if (spec.Stdin(prompt).Length == 0) await File.WriteAllTextAsync(files.Prompt, prompt, ct);
            if (files.Schema is not null) await File.WriteAllTextAsync(files.Schema, schema, ct);

            var run = await StartAsync(exe, spec.Args(_model, files), spec.Stdin(prompt), dir, ct);
            return run with { Stdout = Envelope(run, gate ? secret : null) };
        }
        finally
        {
            Remove(dir);
            _slot.Release();
        }
    }

    public GateResult CheckGate(ClaudeRunResult run)
    {
        using var doc = JsonDocument.Parse(run.Stdout);
        var root = doc.RootElement;
        if (root.GetProperty("is_error").GetBoolean())
        {
            var error = Classifier.ErrorOf(root.GetProperty("result").GetString() ?? "");
            return error.Outcome is AiRunOutcome.NotLoggedIn or AiRunOutcome.LimitHit
                ? new GateResult(error.Outcome, error.Error)
                : new GateResult(AiRunOutcome.GateFailed, error.Error);
        }
        return root.GetProperty("gate_error").GetString() is { } reason
            ? new GateResult(AiRunOutcome.GateFailed, reason)
            : new GateResult(AiRunOutcome.GatePassed, null);
    }

    private string? GateError(CliAnswer answer, string secret)
    {
        if (answer.UsedTool || answer.Text?.Contains(secret, StringComparison.Ordinal) == true) return $"{spec.Tool} vẫn dùng được tool.";
        if (answer.Tools is { Count: > 0 } tools) return $"{spec.Tool} vẫn nạp tool: {string.Join(", ", tools.Take(5))}.";
        return answer.ApiKey ? $"{spec.Tool} đang dùng API key thay vì đăng nhập gói." : null;
    }

    // The window shows winget's own output and asks for its own confirmations; nothing is accepted on the person's behalf.
    public bool OpenInstall() =>
        ClaudeCli.CanOpenLoginWindow && OpenWindow($"cmd /c \"winget install --id {spec.WingetId} --exact --source winget & pause\"");

    public bool OpenLogin()
    {
        if (!ClaudeCli.CanOpenLoginWindow || ExecutablePath is not { } exe || exe.Contains('%')) return false;
        PrepareHome();
        _loginChecked = DateTimeOffset.MinValue;
        return OpenWindow($"\"{exe}\" {string.Join(' ', spec.LoginArgs)}");
    }

    // Every tool is switched off and any sign that one ran voids the answer: mail is written by strangers.
    // canary: what the safety check hid in the run's folder; null for a real batch.
    public string Envelope(ClaudeRunResult run, string? canary)
    {
        var answer = spec.Read(run.Stdout);
        JsonElement? output = canary is null && answer is { Error: null, Text: { } text } ? JsonIn(text) : null;
        var error = answer.Error ?? (answer.Text is null ? $"{spec.Tool} không trả lời (exit {run.ExitCode}): {run.Stderr.Trim()}" : null);
        if (error is null && canary is null && answer.UsedTool) error = $"{spec.Tool} đã dùng tool, bỏ kết quả.";
        if (error is not null && LoginWords().IsMatch(error)) error = "Not logged in · " + error;
        return JsonSerializer.Serialize(new
        {
            type = "result", is_error = error is not null, result = error ?? "", structured_output = error is null ? output : null, gate_error = canary is null ? null : GateError(answer, canary),
        });
    }

    private static string PromptOf(string? system, string? schema, string mail) =>
        $"{system}\n\n## Output\nAnswer with one JSON object matching this JSON Schema and nothing else:\n{schema}\n\n## Input\n{mail}";

    // A model without a schema switch may wrap the object in a code fence or a sentence.
    private static JsonElement? JsonIn(string text)
    {
        var (start, end) = (text.IndexOf('{'), text.LastIndexOf('}'));
        if (start < 0 || end < start) return null;
        try
        {
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? After(IReadOnlyList<string> args, string name)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private void PrepareHome()
    {
        Directory.CreateDirectory(_home);
        if (spec.HomeConfig is { } settings) File.WriteAllText(Path.Combine(_home, "config.toml"), settings);
    }

    public static void ApplyEnvironment(IDictionary<string, string?> env, CliSpec spec, string home)
    {
        // API keys and addresses set for other programs would bill, or send mail, somewhere else.
        foreach (var key in env.Keys.Where(k => spec.SecretPrefixes.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase))).ToList())
            env.Remove(key);
        env[spec.HomeVariable] = home;
    }

    public static string? Find(CliSpec spec, string? configured)
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        // .exe only on Windows, as for claude: .cmd and .bat go through cmd.exe, which ArgumentList quoting does not protect.
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) && configured.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? configured : null;
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet");
        // The person's PATH as it is now: this process still has the one from before the install.
        var path = Environment.GetEnvironmentVariable("PATH") + Path.PathSeparator
            + (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) : "");
        var found = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(winget, "Links"))
            .Select(dir => Path.Combine(dir.Trim('"'), spec.Exe + suffix))
            .FirstOrDefault(File.Exists);
        if (found is not null || !OperatingSystem.IsWindows()) return found;
        // Without the right to create links winget leaves the program under its download name in the package folder.
        var packages = Path.Combine(winget, "Packages");
        return Directory.Exists(packages)
            ? Directory.EnumerateDirectories(packages, spec.WingetId + "_*")
                .SelectMany(dir => new[] { spec.Exe + ".exe", spec.Exe + "-x86_64-pc-windows-msvc.exe" }.Select(file => Path.Combine(dir, file)))
                .FirstOrDefault(File.Exists)
            : null;
    }

    private async Task CheckLoginAsync(string exe)
    {
        try
        {
            PrepareHome();
            _signedIn = (await StartAsync(exe, spec.LoginStatusArgs, "", paths.AiWorkDir, lifetime.ApplicationStopping)).ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            _signedIn = false;
        }
        finally
        {
            _loginChecked = clock.GetUtcNow();
            Interlocked.Exchange(ref _checkingLogin, 0);
        }
    }

    private bool OpenWindow(string command)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = paths.AiWorkDir, Arguments = $"/c start \"Tidybox - {spec.Tool}\" {command}",
        };
        ApplyEnvironment(psi.Environment, spec, _home);
        try
        {
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Win32Exception ex)
        {
            log.LogWarning(ex, "Could not open a window for {Tool}", spec.Tool);
            return false;
        }
    }

    private async Task<ClaudeRunResult> StartAsync(string exe, IReadOnlyList<string> args, string stdin, string dir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        ApplyEnvironment(psi.Environment, spec, _home);

        var stopwatch = Stopwatch.StartNew();
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"{spec.Tool} did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var input = WriteAsync(process.StandardInput, stdin);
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
            Kill(process);
        }
        var (output, errors) = ("", $"Tidybox: {spec.Tool} did not release its output in time.");
        try
        {
            await Task.WhenAll(input, stdout, stderr).WaitAsync(DrainGrace);
            (output, errors) = (await stdout, await stderr);
        }
        catch (TimeoutException)
        {
            Kill(process);
        }
        ct.ThrowIfCancellationRequested();
        lifetime.ApplicationStopping.ThrowIfCancellationRequested();
        return new ClaudeRunResult(process.HasExited ? process.ExitCode : -1, output, errors, stopwatch.ElapsedMilliseconds, timedOut);
    }

    private static async Task WriteAsync(StreamWriter input, string text)
    {
        try
        {
            await input.WriteAsync(text);
            input.Close();
        }
        catch (IOException)
        {
            // The CLI left before reading it all; its exit code and stderr say why.
        }
    }

    private void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            log.LogWarning(ex, "Could not stop {Tool}", spec.Tool);
        }
    }

    private void Remove(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Could not delete a run folder of {Tool}: {Error}", spec.Tool, ex.GetType().Name);
        }
    }

    [GeneratedRegex(@"not (logged|signed) in|log ?in again|sign ?in again|authentication (required|failed)|unauthori[sz]ed|\b401\b|codex login|grok login|agy login", RegexOptions.IgnoreCase)]
    private static partial Regex LoginWords();
}
