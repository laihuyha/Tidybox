using Tidybox.Accounts;

namespace Tidybox.Tests;

public class OAuthStateStoreTests
{
    private readonly ManualClock _clock = new();

    [Fact]
    public void Take_ReturnsVerifierOnlyOnce()
    {
        var store = new OAuthStateStore(_clock);
        var state = store.Add("verifier-1");

        Assert.Equal(64, state.Length);
        Assert.Equal("verifier-1", store.Take(state)?.CodeVerifier);
        Assert.Null(store.Take(state));
    }

    [Fact]
    public void Take_RejectsExpiredUnknownAndEmptyState()
    {
        var store = new OAuthStateStore(_clock);
        var state = store.Add("verifier-1");
        _clock.Now += TimeSpan.FromMinutes(11);

        Assert.Null(store.Take(state));
        Assert.Null(store.Take("unknown"));
        Assert.Null(store.Take(null));
        Assert.Null(store.Take(""));
    }

    [Fact]
    public void Add_GivesDifferentStates()
    {
        var store = new OAuthStateStore(_clock);
        Assert.NotEqual(store.Add("a"), store.Add("b"));
    }
}
