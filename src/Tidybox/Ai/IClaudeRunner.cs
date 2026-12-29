using Tidybox.Data;

namespace Tidybox.Ai;

public interface IClaudeRunner
{
    string? ExecutablePath { get; }
    string Model { get; }
    Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct);
    // Null when claude.exe is missing or does not answer.
    Task<string?> GetVersionAsync(CancellationToken ct);

    string Name => "Claude";
    // The program to install for it; null for Claude, whose install and sign-in have a place of their own.
    string? Tool => null;
    bool SignedIn => true;
    string? PolicyFound() => SafetyGate.PolicyFound();
    GateResult CheckGate(ClaudeRunResult run) => SafetyGate.Check(run.Stdout);
    // The AI handling mail right now: only a priority list (FallbackRunner) has another one than itself.
    IClaudeRunner Current => this;
    // How a call of `runner` went. True when another AI takes over, so nothing needs to pause.
    bool Report(IClaudeRunner runner, AiRunOutcome outcome) => false;
}
