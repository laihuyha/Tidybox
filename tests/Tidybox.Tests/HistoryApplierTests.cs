using Tidybox.Sync;

namespace Tidybox.Tests;

public sealed class HistoryApplierTests
{
    private static readonly Dictionary<string, IReadOnlyList<string>> NothingKnown = [];

    [Fact]
    public void MailListedTwice_IsFetchedOnce()
    {
        var plan = HistoryApplier.Plan([Added("m1", "INBOX"), Added("m1", "INBOX", "UNREAD"), Added("m2", "INBOX")], NothingKnown);

        Assert.Equal(["m1", "m2"], plan.ToFetch);
    }

    [Fact]
    public void Drafts_AreNotFetched()
    {
        var plan = HistoryApplier.Plan([Added("d1", "DRAFT"), Added("s1", "SENT")], NothingKnown);

        Assert.Equal(["s1"], plan.ToFetch);
    }

    [Fact]
    public void DraftSentUnderItsOwnId_IsFetched()
    {
        var plan = HistoryApplier.Plan([Added("d1", "DRAFT"), LabelsRemoved("d1", "DRAFT"), LabelsAdded("d1", "SENT")], NothingKnown);

        Assert.Equal(["d1"], plan.ToFetch);
    }

    [Fact]
    public void MailAddedThenDeletedInOneBatch_IsNotFetched()
    {
        var plan = HistoryApplier.Plan([Added("m1", "INBOX"), Deleted("m1")], NothingKnown);

        Assert.Empty(plan.ToFetch);
        Assert.Empty(plan.Deleted);
    }

    [Fact]
    public void KnownMail_IsNotFetchedAgain()
    {
        var plan = HistoryApplier.Plan([Added("m1", "INBOX")], Known("m1", "INBOX"));

        Assert.Empty(plan.ToFetch);
    }

    [Fact]
    public void LabelChangeOnUnknownMail_IsIgnored()
    {
        var plan = HistoryApplier.Plan([LabelsAdded("old", "STARRED")], NothingKnown);

        Assert.Empty(plan.NewLabels);
        Assert.Empty(plan.ToFetch);
    }

    [Fact]
    public void LabelChanges_ReplayInOrder()
    {
        var plan = HistoryApplier.Plan(
            [LabelsAdded("m1", "STARRED"), LabelsRemoved("m1", "UNREAD"), LabelsAdded("m1", "UNREAD"), LabelsRemoved("m1", "STARRED")],
            Known("m1", "INBOX", "UNREAD"));

        Assert.Equal(["INBOX", "UNREAD"], plan.NewLabels["m1"]);
    }

    [Fact]
    public void ReplayingTheSameChanges_EndsOnTheSameLabels()
    {
        HistoryChange[] changes = [LabelsRemoved("m1", "INBOX"), LabelsAdded("m1", "Label_9")];

        var first = HistoryApplier.Plan(changes, Known("m1", "INBOX"));
        var again = HistoryApplier.Plan(changes, Known("m1", [.. first.NewLabels["m1"]]));

        Assert.Equal(first.NewLabels["m1"], again.NewLabels["m1"]);
    }

    [Fact]
    public void DeletedKnownMail_IsReportedAndItsLabelChangesDropped()
    {
        var plan = HistoryApplier.Plan([LabelsAdded("m1", "STARRED"), Deleted("m1"), Deleted("never-seen")], Known("m1", "INBOX"));

        Assert.Equal(["m1"], plan.Deleted);
        Assert.Empty(plan.NewLabels);
    }

    private static HistoryChange Added(string id, params string[] labels) => new(HistoryKind.Added, id, labels);
    private static HistoryChange LabelsAdded(string id, params string[] labels) => new(HistoryKind.LabelsAdded, id, labels);
    private static HistoryChange LabelsRemoved(string id, params string[] labels) => new(HistoryKind.LabelsRemoved, id, labels);
    private static HistoryChange Deleted(string id) => new(HistoryKind.Deleted, id, []);
    private static Dictionary<string, IReadOnlyList<string>> Known(string id, params string[] labels) => new() { [id] = labels };
}
