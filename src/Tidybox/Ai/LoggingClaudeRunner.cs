namespace Tidybox.Ai;

// Logs sizes and outcome only: prompts and answers carry email content.
public sealed class LoggingClaudeRunner(IClaudeRunner inner, ILogger<LoggingClaudeRunner> log) : IClaudeRunner
{
    public string? ExecutablePath => inner.ExecutablePath;
    public string Model => inner.Model;
    public string Name => inner.Name;
    public string? Tool => inner.Tool;
    public bool SignedIn => inner.SignedIn;
    public string? PolicyFound() => inner.PolicyFound();
    public GateResult CheckGate(ClaudeRunResult run) => inner.CheckGate(run);

    public async Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct)
    {
        var kind = args.Contains("stream-json") ? "check" : "run";
        try
        {
            var result = await inner.RunAsync(args, stdin, ct);
            log.Log(result.ExitCode == 0 && !result.TimedOut ? LogLevel.Information : LogLevel.Warning,
                "{Name} {Kind} ({Model}) exit {ExitCode}, timed out {TimedOut}, in {ElapsedMs} ms: {InputChars} chars in, {OutputChars} chars out",
                inner.Name, kind, inner.Model, result.ExitCode, result.TimedOut, result.DurationMs, stdin.Length, result.Stdout.Length);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("{Name} {Kind} ({Model}) failed: {Error}", inner.Name, kind, inner.Model, ex.GetType().Name);
            throw;
        }
    }

    public Task<string?> GetVersionAsync(CancellationToken ct) => inner.GetVersionAsync(ct);
}
