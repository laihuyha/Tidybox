using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Resort;
using Tidybox.Rules;
using Tidybox.Sync;

namespace Tidybox.Tests;

// The whole app over HTTP, on a throwaway data dir with no client_secret.json: nothing here can reach Gmail or claude.
internal sealed class TidyboxApp : WebApplicationFactory<Program>
{
    public const int Port = 5199;
    public const string Origin = "http://127.0.0.1:5199";

    private readonly string _dataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TidyboxTestTmp", Guid.NewGuid().ToString("N"));

    private static readonly Type[] Workers = [typeof(HistoryPoller), typeof(ResortWorker), typeof(AiWorker)];

    private readonly (string Key, string Value)[] _settings;

    public TidyboxApp(params (string Key, string Value)[] settings) => _settings = settings;

    public string DataDir => _dataDir;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Tidybox:DataDir", _dataDir);
        builder.UseSetting("Tidybox:Port", Port.ToString());
        foreach (var (key, value) in _settings) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            foreach (var worker in services.Where(s => s.ServiceType == typeof(IHostedService) && Workers.Contains(s.ImplementationType)).ToList())
                services.Remove(worker);
        });
    }

    public HttpClient Browser()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("Origin", Origin);
        return client;
    }

    public async Task SeedAsync(Action<TidyboxDb> seed)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<TidyboxDb>>().CreateDbContextAsync();
        seed(db);
        await db.SaveChangesAsync();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dataDir, recursive: true); }
        catch (IOException) { }
    }
}

public sealed class EndpointTests : IDisposable
{
    private const string NoClientSecret = "Chưa có client_secret.json.";

    private readonly TidyboxApp _app = new();

    public void Dispose() => _app.Dispose();

    private static Account AccountOf(string id) => new() { Id = id, Email = $"{id}@example.com", ConnectedAtUtc = DateTime.UtcNow };

    private static Message MessageOf(long id, string accountId) => new()
    {
        Id = id, AccountId = accountId, GmailId = $"g{id}", LabelIdsJson = "[\"INBOX\"]", IsInbound = true,
        FromAddress = "shop@shop.example", FromDomain = "shop.example", Subject = $"Thư {id}", InternalDateUtc = DateTime.UtcNow,
    };

    private static AiJob JobOf(long id, long messageId, AiJobState state, string? error = null) => new()
    {
        Id = id, MessageId = messageId, State = state, Category = Categories.Promotions, Confidence = 0.95, Reason = "quảng cáo", Error = error,
    };

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Keys(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];

    [Fact]
    public void TheAppUnderTest_UsesTheThrowawayDataDir_NotTheRealOne()
    {
        var root = _app.Services.GetRequiredService<AppPaths>().Root;

        Assert.Contains($"{Path.DirectorySeparatorChar}TidyboxTestTmp{Path.DirectorySeparatorChar}", root);
        Assert.False(File.Exists(Path.Combine(root, "client_secret.json")));
    }

    [Fact]
    public async Task Post_WithoutTheAppsOwnOrigin_IsRefused_GetIsNot()
    {
        using var stranger = _app.CreateClient();
        stranger.DefaultRequestHeaders.Add("Origin", "http://evil.example");
        using var bare = _app.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsJsonAsync("/api/ai/disable", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bare.PostAsJsonAsync("/api/ai/disable", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bare.GetAsync("/api/rules")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _app.Browser().PostAsJsonAsync("/api/ai/disable", new { })).StatusCode);
    }

    [Fact]
    public async Task ApiResponses_AreNotCached_AndCarryTheSecurityHeaders()
    {
        var response = await _app.CreateClient().GetAsync("/api/rules");

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task AiApply_EveryAccountFailing_IsReportedPerAccount_NotAsOneError()
    {
        await _app.SeedAsync(db =>
        {
            db.Accounts.AddRange(AccountOf("a"), AccountOf("b"));
            db.Messages.AddRange(MessageOf(1, "a"), MessageOf(2, "b"));
            db.AiJobs.AddRange(JobOf(1, 1, AiJobState.Ready), JobOf(2, 2, AiJobState.NeedsReview));
        });

        var body = await JsonOf(await _app.Browser().PostAsJsonAsync("/api/ai/apply", new { }));

        Assert.Equal(["applied", "skipped", "failed"], Keys(body));
        Assert.Equal((0, 0), (body.GetProperty("applied").GetInt32(), body.GetProperty("skipped").GetInt32()));
        var failed = body.GetProperty("failed").EnumerateArray()
            .Select(f => (f.GetProperty("accountId").GetString(), f.GetProperty("reason").GetString())).OrderBy(f => f.Item1);
        Assert.Equal([("a", NoClientSecret), ("b", NoClientSecret)], failed);
    }

    [Theory]
    [InlineData(0.4)]
    [InlineData(1.1)]
    public async Task AiApply_ConfidenceOutsideRange_IsABadRequest(double minConfidence)
    {
        var response = await _app.Browser().PostAsJsonAsync("/api/ai/apply", new { minConfidence });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReviewApply_JobsThatAreGone_CountAsSkipped_TheRestFailPerAccount()
    {
        await _app.SeedAsync(db =>
        {
            db.Accounts.Add(AccountOf("a"));
            db.Messages.Add(MessageOf(1, "a"));
            db.AiJobs.Add(JobOf(1, 1, AiJobState.NeedsReview));
        });

        var body = await JsonOf(await _app.Browser().PostAsJsonAsync("/api/review/apply", new
        {
            items = new[] { new { jobId = 1, category = Categories.Promotions }, new { jobId = 99, category = Categories.Promotions } },
        }));

        Assert.Equal(["applied", "skipped", "failed"], Keys(body));
        Assert.Equal((0, 1), (body.GetProperty("applied").GetInt32(), body.GetProperty("skipped").GetInt32()));
        var failure = Assert.Single(body.GetProperty("failed").EnumerateArray().ToList());
        Assert.Equal(("a", NoClientSecret), (failure.GetProperty("accountId").GetString(), failure.GetProperty("reason").GetString()));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"jobId\":1,\"category\":\"không-có\"}]")]
    [InlineData("[{\"jobId\":1,\"category\":\"Quảng cáo\"},{\"jobId\":1,\"category\":\"Quảng cáo\"}]")]
    public async Task ReviewApply_BadSelection_IsABadRequest(string items)
    {
        var content = new StringContent($"{{\"items\":{items}}}", System.Text.Encoding.UTF8, "application/json");

        var response = await _app.Browser().PostAsync("/api/review/apply", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReviewList_ShowsWhyGmailRefused_InPlaceOfTheModelsReason()
    {
        await _app.SeedAsync(db =>
        {
            db.Accounts.Add(AccountOf("a"));
            db.Messages.AddRange(MessageOf(1, "a"), MessageOf(2, "a"));
            db.AiJobs.AddRange(JobOf(1, 1, AiJobState.NeedsReview, AiApply.GmailRefused), JobOf(2, 2, AiJobState.NeedsReview));
        });

        var body = await JsonOf(await _app.CreateClient().GetAsync("/api/review"));

        Assert.Equal(["reviewAll", "minConfidence", "total", "shown", "accuracy", "facets", "items"], Keys(body));
        var reasons = body.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("jobId").GetInt64(), i => i.GetProperty("reason").GetString());
        Assert.Equal(AiApply.GmailRefused, reasons[1]);
        Assert.Equal("quảng cáo", reasons[2]);
        var refused = body.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("jobId").GetInt64(), i => i.GetProperty("refused").GetBoolean());
        Assert.Equal((true, false), (refused[1], refused[2]));
    }

    [Fact]
    public async Task AccountList_CarriesSyncError_NullWhenSyncIsHealthy()
    {
        await _app.SeedAsync(db => db.Accounts.Add(AccountOf("a")));

        var body = await JsonOf(await _app.CreateClient().GetAsync("/api/accounts"));

        var account = Assert.Single(body.EnumerateArray().ToList());
        Assert.Equal(JsonValueKind.Null, account.GetProperty("syncError").ValueKind);
        Assert.Equal("a@example.com", account.GetProperty("email").GetString());
    }

    [Fact]
    public async Task ClassifyProbe_WhileAiIsOff_IsRefused_AndCallsNobody()
    {
        await _app.Browser().PostAsJsonAsync("/api/ai/disable", new { });

        var response = await _app.Browser().PostAsJsonAsync("/api/ai/probe", new { });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<TidyboxDb>>().CreateDbContextAsync();
        Assert.Equal(0, await db.AiRuns.CountAsync());
    }

    [Fact]
    public async Task AiStatus_KeepsItsShape()
    {
        var body = await JsonOf(await _app.CreateClient().GetAsync("/api/ai"));

        Assert.Equal(
            ["enabled", "reviewAll", "running", "pausedUntilUtc", "reason", "loginFailed", "callsToday", "dailyCalls", "queued", "ready", "needsReview", "applied", "results", "accounts", "providers"],
            Keys(body));
    }

    [Fact]
    public async Task AiPriority_IsSaved_AndRefusesUnknownRepeatedOrNoAi()
    {
        var browser = _app.Browser();

        foreach (var bad in new[] { Array.Empty<string>(), ["Claude", "Claude"], ["Claude", "Nobody"] })
            Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/ai/priority", new { names = bad })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/api/ai/priority", new { names = new[] { "Claude" } })).StatusCode);

        await using var db = await _app.Services.GetRequiredService<IDbContextFactory<TidyboxDb>>().CreateDbContextAsync();
        Assert.Equal("Claude", db.AiStates.Single().Priority);
    }

    [Fact]
    public async Task AiProviders_OnlyClaudeIsOnAtFirst_AndAnUnknownOneCannotBeInstalled()
    {
        var body = await JsonOf(await _app.CreateClient().GetAsync("/api/ai"));

        Assert.Equal([("Claude", true), ("ChatGPT", false), ("Gemini", false), ("Grok", false)],
            body.GetProperty("providers").EnumerateArray().Select(p => (p.GetProperty("name").GetString()!, p.GetProperty("on").GetBoolean())));
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Browser().PostAsync("/api/ai/providers/calc/install", null)).StatusCode);
    }
}
