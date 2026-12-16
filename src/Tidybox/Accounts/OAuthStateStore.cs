using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Tidybox.Accounts;

public sealed record PendingAuth(string CodeVerifier, DateTimeOffset ExpiresAt);

public sealed class OAuthStateStore(TimeProvider clock)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, PendingAuth> _pending = new();

    public string Add(string codeVerifier)
    {
        var now = clock.GetUtcNow();
        foreach (var (key, value) in _pending)
            if (value.ExpiresAt <= now) _pending.TryRemove(key, out _);

        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _pending[state] = new PendingAuth(codeVerifier, now + Ttl);
        return state;
    }

    public PendingAuth? Take(string? state)
    {
        if (string.IsNullOrEmpty(state) || !_pending.TryRemove(state, out var pending)) return null;
        return pending.ExpiresAt > clock.GetUtcNow() ? pending : null;
    }
}
