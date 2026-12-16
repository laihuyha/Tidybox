using System.Collections.Concurrent;

namespace Tidybox.Sync;

// One writer per account at a time: the sync round and the buttons change the same mail and labels.
// ponytail: in-memory locks are enough for one process; a second process on the same database would need a DB lock.
public sealed class AccountLocks
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _byAccount = new();

    public async Task<IDisposable> AcquireAsync(string accountId, CancellationToken ct)
    {
        var gate = _byAccount.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Release(gate);
    }

    private sealed class Release(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }
}
