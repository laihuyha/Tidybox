using Tidybox.Data;

namespace Tidybox.Ai;

public sealed record AiOptions(int DailyCalls, int BatchSize, TimeSpan MaxWait, double AutoApplyMinConfidence, IReadOnlyList<string> OffByDefaultDomains,
    int Concurrency = 1)
{
    public static readonly AiOptions Default = new(150, 25, TimeSpan.FromMinutes(5), 0.8, []);

    // D21: mail of a resort runs only below this share of the daily cap, leaving the rest for new mail.
    public const double BackfillShare = 0.8;

    public static AiOptions FromConfig(IConfiguration config) => new(
        config.GetValue("Ai:DailyCalls", Default.DailyCalls),
        Math.Clamp(config.GetValue("Ai:BatchSize", Default.BatchSize), 1, 50),
        TimeSpan.FromMinutes(config.GetValue("Ai:MaxWaitMinutes", Default.MaxWait.TotalMinutes)),
        config.GetValue("Ai:AutoApplyMinConfidence", Default.AutoApplyMinConfidence),
        config.GetSection("Ai:OffByDefaultDomains").Get<string[]>() ?? [],
        ConcurrencyOf(config));

    public static int ConcurrencyOf(IConfiguration config) => Math.Clamp(config.GetValue("Ai:Concurrency", 1), 1, 8);

    // D19: an account the user never switched keeps the default of its domain.
    public bool IsOn(Account account) =>
        account.AiEnabled ?? !OffByDefaultDomains.Any(d => account.Email.EndsWith("@" + d, StringComparison.OrdinalIgnoreCase));
}
