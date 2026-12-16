using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tidybox.Logging;

namespace Tidybox.Tests;

public sealed class FileLogTests
{
    [Fact]
    public async Task Enabled_WritesJsonLinesUnderTheDataDir()
    {
        using var app = new TidyboxApp();
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FileLogTests").LogWarning("Probe for {AccountId}", "acct-42");

        var line = await FileLogReader.WaitForLineAsync(Path.Combine(app.DataDir, FileLogging.Folder), "acct-42");

        Assert.StartsWith("{", line);
        Assert.Contains("\"@mt\":\"Probe for {AccountId}\"", line);
    }

    [Fact]
    public async Task ApiCall_LogsRouteTemplateAndStatusButNotTheQuery()
    {
        using var app = new TidyboxApp();
        var response = await app.Browser().PostAsync("/api/rules/77/preview?note=leak-me", null);

        var line = await FileLogReader.WaitForLineAsync(Path.Combine(app.DataDir, FileLogging.Folder), "\"@mt\":\"API ");

        Assert.Contains("\"Route\":\"/api/rules/{id:int}/preview\"", line);
        Assert.Contains($"\"Status\":{(int)response.StatusCode}", line);
        Assert.DoesNotContain("leak-me", FileLogReader.ReadAll(Path.Combine(app.DataDir, FileLogging.Folder)));
    }

    [Fact]
    public async Task LinesInsideARun_CarryItsRunId()
    {
        using var app = new TidyboxApp();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FileLogTests");
        using (RunScope.Begin(log, "sync")) log.LogInformation("Round probe {AccountId}", "acct-7");

        var line = await FileLogReader.WaitForLineAsync(Path.Combine(app.DataDir, FileLogging.Folder), "acct-7");

        Assert.Matches("\"RunId\":\"[0-9a-f]{8}\"", line);
        Assert.Contains("\"Run\":\"sync\"", line);
    }

    [Fact]
    public void IdleRounds_AreReportedOncePerPeriod()
    {
        var tally = new IdleTally(TimeSpan.FromHours(1));
        var start = new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

        var reports = Enumerable.Range(0, 241).Select(i => tally.Add(start.AddSeconds(15 * i))).OfType<(int Rounds, DateTimeOffset Since)>().ToList();

        Assert.Equal([(241, start)], reports);
    }

    [Fact]
    public async Task UserWrite_IsLoggedAsAnAction()
    {
        using var app = new TidyboxApp();
        await app.Browser().PostAsync("/api/ai/disable", null);

        var line = await FileLogReader.WaitForLineAsync(Path.Combine(app.DataDir, FileLogging.Folder), "User action");

        Assert.Contains("\"Route\":\"/api/ai/disable\"", line);
    }

    [Fact]
    public async Task DomainInThePath_NeverReachesTheFile()
    {
        using var app = new TidyboxApp();
        await app.Browser().PostAsync("/api/services/secret-bank.example/relabel", null);

        await FileLogReader.WaitForLineAsync(Path.Combine(app.DataDir, FileLogging.Folder), "/api/services/{domain}/relabel");

        Assert.DoesNotContain("secret-bank", FileLogReader.ReadAll(Path.Combine(app.DataDir, FileLogging.Folder)));
    }

    [Fact]
    public void UserAction_KeepsNumbersAndIdsButNoText()
    {
        var counts = UserActionFilter.Counts(new { Applied = 3, Refused = 1L, Done = true, Label = "Hub/SecretBank" });
        var ids = UserActionFilter.Ids(new() { ["id"] = "77", ["domain"] = "secret-bank.example", ["previewId"] = Guid.Empty.ToString() });

        Assert.Equal(["Applied", "Refused", "Done"], counts.Keys);
        Assert.Equal(["id", "previewId"], ids.Keys);
    }

    [Fact]
    public void Disabled_CreatesNoLogFolder()
    {
        using var app = new TidyboxApp(("Tidybox:FileLog:Enabled", "false"));
        _ = app.Services;

        Assert.False(Directory.Exists(Path.Combine(app.DataDir, FileLogging.Folder)));
    }
}

internal static class FileLogReader
{
    // The file sink writes from a background queue, so the line shows up shortly after the call.
    public static async Task<string> WaitForLineAsync(string dir, string needle)
    {
        for (var i = 0; i < 50; i++)
        {
            if (Directory.Exists(dir))
                foreach (var file in Directory.GetFiles(dir, "tidybox-*.json"))
                    if (ReadShared(file).Split('\n').FirstOrDefault(l => l.Contains(needle)) is { } line) return line;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException($"No log line containing {needle} in {dir}");
    }

    public static string ReadAll(string dir) =>
        Directory.Exists(dir) ? string.Concat(Directory.GetFiles(dir, "tidybox-*.json").Select(ReadShared)) : "";

    private static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(stream).ReadToEnd();
    }
}
