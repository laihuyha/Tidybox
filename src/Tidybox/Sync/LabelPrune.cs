using System.Text;
using Tidybox.Rules;

namespace Tidybox.Sync;

public static class LabelPrune
{
    // Only Tidybox's sub-labels such as "Hub/Đơn hàng/Grab", once Gmail counts no mail under them. "Hub", the group labels,
    // labels outside Hub and "Hub/!Claude-Login" stay. Deleting a label never deletes mail. Deepest first, so a branch
    // emptied in one go ("Hub/Hoá đơn/Ngân hàng/X" then "Hub/Hoá đơn/Ngân hàng") goes in one pass.
    // only: the labels an action just took off mail (their parents are checked too); null checks every sub-label.
    public static async Task<IReadOnlyList<string>> EmptyAsync(IMailbox mailbox, bool delete, IReadOnlyCollection<string>? only, CancellationToken ct)
    {
        var names = (await mailbox.ListLabelsAsync(ct)).ToDictionary(p => p.Key, p => p.Value.Normalize(NormalizationForm.FormC));
        var touched = only?.Select(names.GetValueOrDefault).OfType<string>().ToList();
        var left = names.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var empty = new List<string>();
        var candidates = names
            .Where(p => IsSubLabel(p.Value) && (touched is null || touched.Any(t => Under(t, p.Value))))
            .OrderByDescending(p => p.Value.Count(c => c == '/'));
        foreach (var (id, name) in candidates)
        {
            if (left.Any(other => Under(other, name) && !other.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            if (await mailbox.CountMessagesAsync(id, ct) != 0) continue;
            if (delete) await mailbox.DeleteLabelAsync(id, ct);
            left.Remove(name);
            empty.Add(name);
        }
        return empty;
    }

    // After an action: a label that could not be checked or deleted waits for the next prune, the action itself stands.
    public static async Task AfterAsync(IMailbox mailbox, IReadOnlyCollection<string>? removed, ILogger log, CancellationToken ct)
    {
        if (removed is { Count: 0 }) return;
        try
        {
            await EmptyAsync(mailbox, delete: true, removed, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Could not delete the labels the action emptied; they stay until the next prune");
        }
    }

    private static bool IsSubLabel(string name) => Categories.Of(name) is not null && name.Count(c => c == '/') >= 2;

    private static bool Under(string label, string parent) =>
        label.Equals(parent, StringComparison.OrdinalIgnoreCase) || label.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);
}
