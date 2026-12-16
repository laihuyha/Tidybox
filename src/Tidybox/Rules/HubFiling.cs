using Microsoft.EntityFrameworkCore;
using Tidybox.Data;
using Tidybox.Sync;

namespace Tidybox.Rules;

// Where a message goes under Hub (D13) and which Hub category labels it carries now, for preview apply, AI and same-kind moves.
public sealed class HubFiling(IMailbox mailbox, IReadOnlyDictionary<string, ServiceDomain> services, IReadOnlyDictionary<string, string>? labelNames)
{
    private readonly Dictionary<string, string> _labelIds = [];

    // Listing Gmail's labels costs a call: callers ask for it only when a message may carry an old Hub label.
    public static async Task<HubFiling> LoadAsync(TidyboxDb db, IMailbox mailbox, bool listLabels, CancellationToken ct)
    {
        var services = await db.ServiceDomains.AsNoTracking().ToDictionaryAsync(s => s.Domain, StringComparer.OrdinalIgnoreCase, ct);
        return new HubFiling(mailbox, services, listLabels ? await mailbox.ListLabelsAsync(ct) : null);
    }

    public string PathOf(string category, Message message) => Categories.LabelPath(category, message.FromDomain, message.DmarcPass, services);

    public async Task<string> LabelIdAsync(string path, CancellationToken ct)
    {
        if (!_labelIds.TryGetValue(path, out var id)) _labelIds[path] = id = await mailbox.EnsureLabelAsync(path, ct);
        return id;
    }

    // One category per message: its other Hub labels go, and undo brings them back.
    public IEnumerable<string> PreviousHub(Message message, string labelId) => labelNames is null
        ? []
        : AccountSync.LabelsOf(message).Where(id => id != labelId && Categories.Of(labelNames.GetValueOrDefault(id)) is not null);
}
