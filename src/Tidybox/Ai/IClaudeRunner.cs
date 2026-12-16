namespace Tidybox.Ai;

public interface IClaudeRunner
{
    string? ExecutablePath { get; }
    string Model { get; }
    Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct);
    // Null when claude.exe is missing or does not answer.
    Task<string?> GetVersionAsync(CancellationToken ct);
}
