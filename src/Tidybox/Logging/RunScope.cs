namespace Tidybox.Logging;

// Every line written inside one worker round carries the same RunId, so a round can be read on its own.
public static class RunScope
{
    public static IDisposable? Begin(ILogger log, string run) =>
        log.BeginScope(new Dictionary<string, object> { ["RunId"] = Guid.NewGuid().ToString("N")[..8], ["Run"] = run });
}

public sealed class IdleTally(TimeSpan every)
{
    private DateTimeOffset? _since;
    private int _rounds;

    // Null until 'every' has passed since the first idle round counted; then the tally starts again.
    public (int Rounds, DateTimeOffset Since)? Add(DateTimeOffset now)
    {
        _since ??= now;
        _rounds++;
        if (now - _since < every) return null;
        var report = (_rounds, _since.Value);
        (_since, _rounds) = (null, 0);
        return report;
    }
}
