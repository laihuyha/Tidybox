namespace Tidybox.Sync;

public sealed record HistoryPlan(
    IReadOnlyList<string> ToFetch,
    IReadOnlyDictionary<string, IReadOnlyList<string>> NewLabels,
    IReadOnlySet<string> Deleted);

public static class HistoryApplier
{
    // knownLabels: label ids stored for the messages already in the database, by Gmail id.
    public static HistoryPlan Plan(IReadOnlyList<HistoryChange> changes, IReadOnlyDictionary<string, IReadOnlyList<string>> knownLabels)
    {
        var deleted = changes.Where(c => c.Kind == HistoryKind.Deleted).Select(c => c.MessageId).ToHashSet();
        var toFetch = changes
            .Where(c => (c.Kind == HistoryKind.Added && !c.LabelIds.Contains("DRAFT")
                    // Covers a draft that is sent under its own id instead of a new one.
                    || c.Kind == HistoryKind.LabelsAdded && c.LabelIds.Contains("SENT"))
                && !deleted.Contains(c.MessageId)
                && !knownLabels.ContainsKey(c.MessageId))
            .Select(c => c.MessageId)
            .Distinct()
            .ToList();

        // Replaying the changes in order is idempotent: each one sets a label present or absent, so re-reading history after
        // a crash ends on the same labels.
        var labels = new Dictionary<string, List<string>>();
        foreach (var change in changes)
        {
            if (change.Kind is not (HistoryKind.LabelsAdded or HistoryKind.LabelsRemoved)) continue;
            if (deleted.Contains(change.MessageId) || !knownLabels.TryGetValue(change.MessageId, out var stored)) continue;

            if (!labels.TryGetValue(change.MessageId, out var current))
                labels[change.MessageId] = current = [.. stored];
            if (change.Kind == HistoryKind.LabelsAdded)
                current.AddRange(change.LabelIds.Where(l => !current.Contains(l)));
            else
                current.RemoveAll(change.LabelIds.Contains);
        }

        return new HistoryPlan(
            toFetch,
            labels.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value),
            deleted.Where(knownLabels.ContainsKey).ToHashSet());
    }
}
