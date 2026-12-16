using Microsoft.Extensions.Logging;
using Tidybox.Ai;

namespace Tidybox.Tests;

public sealed class LoggingClaudeRunnerTests
{
    private readonly FakeClaude _inner = new();
    private readonly ListLogger<LoggingClaudeRunner> _log = new();

    [Fact]
    public async Task Run_LogsSizesAndExitButNeverThePromptOrAnswer()
    {
        _inner.ClassifyStdout = "answer-SecretBank";
        var runner = new LoggingClaudeRunner(_inner, _log);

        await runner.RunAsync(["-p"], """[{"subject":"SecretBank statement"}]""", CancellationToken.None);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(("run", 0, "answer-SecretBank".Length), (entry["Kind"], entry["ExitCode"], entry["OutputChars"]));
        Assert.DoesNotContain("SecretBank", _log.AllText());
    }

    [Fact]
    public async Task GateCheck_IsLoggedAsCheck()
    {
        await new LoggingClaudeRunner(_inner, _log).RunAsync(["--output-format", "stream-json"], "", CancellationToken.None);

        Assert.Equal("check", Assert.Single(_log.Entries)["Kind"]);
    }
}
