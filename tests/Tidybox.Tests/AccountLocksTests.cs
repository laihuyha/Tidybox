using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class AccountLocksTests
{
    private readonly AccountLocks _locks = new();

    [Fact]
    public async Task SameAccount_SecondWriterWaitsForTheFirst()
    {
        var first = await _locks.AcquireAsync("a", CancellationToken.None);
        var second = _locks.AcquireAsync("a", CancellationToken.None);

        await Task.Delay(50);
        Assert.False(second.IsCompleted);

        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(1))).Dispose();
    }

    [Fact]
    public async Task OtherAccount_DoesNotWait()
    {
        using var first = await _locks.AcquireAsync("a", CancellationToken.None);

        var other = _locks.AcquireAsync("b", CancellationToken.None);

        (await other.WaitAsync(TimeSpan.FromSeconds(1))).Dispose();
    }

    [Fact]
    public async Task DisposingTwice_ReleasesOnce()
    {
        var first = await _locks.AcquireAsync("a", CancellationToken.None);
        first.Dispose();
        first.Dispose();

        using var second = await _locks.AcquireAsync("a", CancellationToken.None);
        var third = _locks.AcquireAsync("a", CancellationToken.None);

        await Task.Delay(50);
        Assert.False(third.IsCompleted);
    }

    [Fact]
    public async Task Waiting_StopsOnCancel()
    {
        using var first = await _locks.AcquireAsync("a", CancellationToken.None);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _locks.AcquireAsync("a", cancel.Token));
    }
}
