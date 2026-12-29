using Tidybox.Data;

namespace Tidybox.Ai;

public sealed record AiProvider(string Name, string? Tool, bool On, bool Installed, bool SignedIn, bool Current, DateTime? RestingUntilUtc);

// AIs in the order the person set, one at a time: the first that is installed, signed in and not resting handles the mail. One that fails
// rests for an hour, then gets its place back. Versions must differ between AIs: a change of version is what makes
// AiRunner run the safety check again before real mail goes to the next one.
public sealed class FallbackRunner(IReadOnlyList<IClaudeRunner> runners, TimeProvider clock, ILogger<FallbackRunner> log) : IClaudeRunner
{
    public const int MaxFailuresInARow = 3;
    private static readonly TimeSpan Rest = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private IReadOnlyList<IClaudeRunner>? _chosen;
    // shortcut: kept in memory, so a restart tries the first AI again; store it if that costs too many calls.
    private readonly Dictionary<IClaudeRunner, DateTimeOffset> _restUntil = [];
    private readonly Dictionary<IClaudeRunner, int> _failures = [];

    public IClaudeRunner Current
    {
        get
        {
            lock (_lock) return Available() ?? Order[0];
        }
    }

    public string Name => Current.Name;
    public string? ExecutablePath => Current.ExecutablePath;
    public string Model => Current.Model;
    public Task<ClaudeRunResult> RunAsync(IReadOnlyList<string> args, string stdin, CancellationToken ct) => Current.RunAsync(args, stdin, ct);
    public Task<string?> GetVersionAsync(CancellationToken ct) => Current.GetVersionAsync(ct);

    // False, and nothing changes, unless every name is known, used once, and there is at least one.
    public bool SetOrder(IReadOnlyList<string> names)
    {
        var order = names.Distinct().Select(n => runners.FirstOrDefault(r => r.Name == n)).OfType<IClaudeRunner>().ToList();
        if (order.Count == 0 || order.Count != names.Count) return false;
        lock (_lock) _chosen = order;
        return true;
    }

    // Try the first choice again at once, such as after signing in again.
    public void WakeAll()
    {
        lock (_lock)
        {
            _restUntil.Clear();
            _failures.Clear();
        }
    }

    // The AIs in use in their order, then the ones switched off.
    public IReadOnlyList<AiProvider> Providers()
    {
        lock (_lock)
        {
            var (now, current) = (clock.GetUtcNow(), Available());
            return [.. Order.Concat(runners.Except(Order)).Select(r => new AiProvider(
                r.Name, r.Tool, Order.Contains(r), r.ExecutablePath is not null, r.SignedIn, r == current,
                _restUntil.TryGetValue(r, out var until) && until > now ? until.UtcDateTime : null))];
        }
    }

    public bool Report(IClaudeRunner runner, AiRunOutcome outcome)
    {
        lock (_lock)
        {
            if (outcome is AiRunOutcome.Ok or AiRunOutcome.GatePassed)
            {
                _failures.Remove(runner);
                return false;
            }
            // A slow or garbled answer may be the batch's fault; the login, the plan and the safety check are the AI's.
            if (outcome is AiRunOutcome.Timeout or AiRunOutcome.BatchError)
            {
                var failures = _failures.GetValueOrDefault(runner) + 1;
                _failures[runner] = failures;
                if (failures < MaxFailuresInARow) return false;
            }
            _failures.Remove(runner);
            _restUntil[runner] = clock.GetUtcNow() + Rest;
            var next = Available();
            log.LogWarning("{Name} rests for {Rest} ({Outcome}); next AI: {Next}", runner.Name, Rest, outcome, next?.Name ?? "none");
            return next is not null;
        }
    }

    private IReadOnlyList<IClaudeRunner> Order => _chosen ?? runners;

    private IClaudeRunner? Available()
    {
        var now = clock.GetUtcNow();
        return Order.FirstOrDefault(r => r.ExecutablePath is not null && r.SignedIn && _restUntil.GetValueOrDefault(r) <= now);
    }
}
