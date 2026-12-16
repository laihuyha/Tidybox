using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Tidybox.Data;

// Starter rules and services, loaded once into a new database. After that the database is the only copy:
// everything is added, edited or deleted from the Luật screen, never by changing this file or the code.
public static class Seeds
{
    private const string LoadedFlag = "seed-loaded";

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Data", "seed.json");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task LoadOnceAsync(TidyboxDb db, string path, CancellationToken ct)
    {
        if (await db.AppFlags.AnyAsync(f => f.Key == LoadedFlag, ct)) return;
        // A database seeded before the flag existed already has rules or services.
        if (!await db.Rules.AnyAsync(ct) && !await db.ServiceDomains.AnyAsync(ct))
            await LoadAsync(db, path, ct);
        db.AppFlags.Add(new AppFlag { Key = LoadedFlag });
        await db.SaveChangesAsync(ct);
    }

    private static async Task LoadAsync(TidyboxDb db, string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        var seed = await JsonSerializer.DeserializeAsync<SeedFile>(file, Options, ct)
            ?? throw new InvalidDataException($"{path} is empty.");

        var priority = 0;
        foreach (var rule in seed.Rules)
        {
            rule.Priority = priority++;
            db.Rules.Add(rule);
        }
        db.ServiceDomains.AddRange(
            from service in seed.Services
            from domain in service.Domains
            select new ServiceDomain { Domain = domain, Name = service.Name, IsBank = service.IsBank, Source = ServiceSource.Seed });
    }

    private sealed record SeedFile(List<Rule> Rules, List<SeedService> Services);

    private sealed record SeedService(string Name, bool IsBank, string[] Domains);
}
