using System.Net;
using Google;
using Microsoft.Extensions.Logging;
using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class LoggingMailboxTests
{
    private readonly FakeMailbox _inner = new();
    private readonly ListLogger _log = new();
    private readonly LoggingMailbox _mailbox;

    public LoggingMailboxTests() => _mailbox = new LoggingMailbox(_inner, "acct-1", _log);

    [Fact]
    public async Task ChangeToGmail_IsInformationWithAccountAndCount()
    {
        _inner.Added("m1", []);
        _inner.Added("m2", []);

        await _mailbox.BatchModifyAsync(["m1", "m2"], ["Label_1"], [], CancellationToken.None);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(("BatchModify", "acct-1", 2), (entry["Operation"], entry["AccountId"], entry["Count"]));
    }

    [Fact]
    public async Task Read_IsDebug()
    {
        await _mailbox.ListLabelsAsync(CancellationToken.None);

        Assert.Equal(LogLevel.Debug, Assert.Single(_log.Entries).Level);
    }

    [Fact]
    public async Task Failure_IsLoggedWithStatusAndRethrown()
    {
        _inner.Added("m1", []);
        _inner.FailBatchOn = "m1";
        _inner.BatchFailure = new GoogleApiException("Gmail", "Not Found") { HttpStatusCode = HttpStatusCode.NotFound };

        await Assert.ThrowsAsync<GoogleApiException>(() => _mailbox.BatchModifyAsync(["m1"], ["Label_1"], [], CancellationToken.None));

        Assert.Equal(404, Assert.Single(_log.Entries)["Status"]);
    }

    [Fact]
    public async Task LabelName_IsNeverLogged()
    {
        await _mailbox.EnsureLabelAsync("Hub/Ngân hàng/SecretBank", CancellationToken.None);

        Assert.DoesNotContain("SecretBank", _log.AllText());
    }
}

// Captures structured log state, so a test can check both the level and each named value.
internal sealed class ListLogger<T> : ListLogger, ILogger<T>;

internal class ListLogger : ILogger
{
    public sealed record Entry(LogLevel Level, string Text, IReadOnlyDictionary<string, object?> Values)
    {
        public object? this[string name] => Values.GetValueOrDefault(name);
    }

    public List<Entry> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? pairs.ToDictionary(p => p.Key, p => p.Value) : [];
        lock (Entries) Entries.Add(new Entry(logLevel, formatter(state, exception), values));
    }

    public string AllText() => string.Join('\n', Entries.Select(e => e.Text + " " + string.Join(' ', e.Values.Values)));
}
