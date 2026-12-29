using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tidybox;
using Tidybox.Accounts;
using Tidybox.Actions;
using Tidybox.Ai;
using Tidybox.Data;
using Tidybox.Logging;
using Tidybox.Resort;
using Tidybox.Rules;
using Tidybox.Sync;

var builder = WebApplication.CreateBuilder(args);
var paths = AppPaths.FromConfig(builder.Configuration);
var urls = AppUrls.FromConfig(builder.Configuration);
builder.AddTidyboxFileLog(paths);

builder.WebHost.ConfigureKestrel(k => k.Listen(urls.Address, urls.Port));
builder.Services.Configure<HostFilteringOptions>(o => o.AllowedHosts = [.. urls.AllowedHosts]);
builder.Services
    .AddSingleton(paths)
    .AddSingleton(urls)
    .AddSingleton(TimeProvider.System)
    .AddSingleton<OAuthStateStore>()
    .AddSingleton<SqliteDataStore>()
    .AddSingleton<GmailAuth>()
    .AddSingleton<GmailQuotas>()
    .AddSingleton<AccountLocks>()
    .AddSingleton<SyncHealth>()
    .AddSingleton<ClaudeCli>()
    .AddSingleton(sp => new FallbackRunner(
        [.. sp.GetServices<SubscriptionCli>().Prepend<IClaudeRunner>(sp.GetRequiredService<ClaudeCli>())
            .Select(r => new LoggingClaudeRunner(r, sp.GetRequiredService<ILogger<LoggingClaudeRunner>>()))],
        sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<FallbackRunner>>()))
    .AddSingleton<IClaudeRunner>(sp => sp.GetRequiredService<FallbackRunner>())
    .AddSingleton<AiActivity>()
    .AddHostedService<HistoryPoller>()
    .AddHostedService<ResortWorker>()
    .AddHostedService<AiWorker>();
foreach (var spec in CliSpec.All) builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<SubscriptionCli>(sp, spec));
builder.Services.AddDbContextFactory<TidyboxDb>(o =>
    o.UseSqlite(new SqliteConnectionStringBuilder { DataSource = paths.Database }.ToString()));
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("Tidybox")
    .PersistKeysToFileSystem(new DirectoryInfo(paths.Keys));
// Linux has no DPAPI: the key files rely on the data folder being readable by the service user only (AppPaths).
if (OperatingSystem.IsWindows()) dataProtection.ProtectKeysWithDpapi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

await using (var db = await app.Services.GetRequiredService<IDbContextFactory<TidyboxDb>>().CreateDbContextAsync())
{
    await db.Database.MigrateAsync();
    await Seeds.LoadOnceAsync(db, Seeds.DefaultPath, CancellationToken.None);
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    var priority = (await db.AiStates.AsNoTracking().SingleAsync(s => s.Id == AiState.SingleId)).Priority;
    if (!app.Services.GetRequiredService<FallbackRunner>().SetOrder(priority?.Split(',') ?? ["Claude"]))
        app.Services.GetRequiredService<FallbackRunner>().SetOrder(["Claude"]);
}
await app.Services.GetRequiredService<SqliteDataStore>().DeleteAbandonedPendingAsync();

app.UseMiddleware<RequestLogMiddleware>();
app.UseWebGuards(urls);
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/status", (GmailAuth auth, ClaudeCli claude) => Results.Ok(new
{
    dataDir = paths.Root,
    clientSecretPath = paths.ClientSecret,
    clientSecretFound = auth.ClientSecretFound,
    claudePath = claude.ExecutablePath,
    claudeConfigDir = paths.ClaudeConfig,
    claudeModel = claude.Model,
}));
app.MapAccountEndpoints();
app.MapRuleEndpoints();
app.MapActionEndpoints();
app.MapResortEndpoints();
app.MapAiEndpoints();
app.MapReviewEndpoints();
app.MapConsistencyEndpoints();

app.Logger.LogInformation("Tidybox: {Url}", urls.Origin);
app.Run();
