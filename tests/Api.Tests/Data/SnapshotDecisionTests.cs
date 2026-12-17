using Budgeting.Api.Data;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// The snapshot's decisions on the provider-neutral copy record (docs/SPEC.md 6.2 and 4.33), each run on copies read the way
/// each provider reads them: Postgres from a copy's note, sqlite from its file name. One set of rules, so the two cannot drift.
/// </summary>
public class SnapshotDecisionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Providers => new() { "postgres", "sqlite" };

    /// <summary>Copies of the database <c>budget</c> as the provider reads them; a state of Unknown seeds an unreadable note or name.</summary>
    private static IReadOnlyList<SnapshotCopy> Copies(string provider, params (string Stamp, SnapshotState State, int Applied)[] seeds)
    {
        if (provider == "postgres")
            return DatabaseSnapshot.CopiesOf("budget", seeds.Select(s => ("budget_snap_" + s.Stamp, (string?)(s.State == SnapshotState.Unknown
                ? "taken by hand"
                : DatabaseSnapshot.NoteText(new SnapshotNote(s.State, s.Applied, "M" + s.Applied, "1.0.0", "budget"))))));
        return seeds.Select(s => SqliteSnapshot.Read(s.State switch
        {
            SnapshotState.Pending => $"budget_snap_{s.Stamp}_{s.Applied}_pending.db",
            SnapshotState.Good => $"budget_snap_{s.Stamp}_{s.Applied}_good.db",
            _ => $"budget_snap_{s.Stamp}_{s.Applied}_kept.db",
        }, "budget")!).ToList();
    }

    /// <summary>The stamps of the named copies, in the order given, so one assertion serves both providers' names.</summary>
    private static string[] Stamps(IEnumerable<string?> names) =>
        names.Select(n => n is null ? "" : n.Substring("budget_snap_".Length, 14)).ToArray();

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_pending_copy_from_within_a_day_is_reused_the_fewest_applied_first_then_the_oldest(string provider)
    {
        var copies = Copies(provider,
            ("20261206030000", SnapshotState.Pending, 41), ("20261206020000", SnapshotState.Pending, 40),
            ("20261206010000", SnapshotState.Pending, 40), ("20261101000000", SnapshotState.Good, 30));

        Assert.Equal(["20261206010000"], Stamps([DatabaseSnapshot.ToReuse(copies, Now)]));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_pending_copy_older_than_a_day_is_never_reused_and_is_reported_stale(string provider)
    {
        var recent = Copies(provider, ("20261205130000", SnapshotState.Pending, 40)); // 23 hours before Now
        var stale = Copies(provider, ("20261205110000", SnapshotState.Pending, 40));  // 25 hours before Now

        Assert.Equal(["20261205130000"], Stamps([DatabaseSnapshot.ToReuse(recent, Now)]));
        Assert.Empty(DatabaseSnapshot.StalePending(recent, Now));
        Assert.Null(DatabaseSnapshot.ToReuse(stale, Now));
        Assert.Equal(["20261205110000"], Stamps(DatabaseSnapshot.StalePending(stale, Now)));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_good_copy_is_never_reused(string provider) =>
        Assert.Null(DatabaseSnapshot.ToReuse(Copies(provider, ("20261206110000", SnapshotState.Good, 40)), Now));

    [Theory]
    [MemberData(nameof(Providers))]
    public void Settling_marks_pending_copies_good_keeps_the_copy_taken_and_fills_good_to_two_by_most_applied(string provider)
    {
        var copies = Copies(provider,
            ("20261206010000", SnapshotState.Pending, 5), ("20261101000000", SnapshotState.Good, 40),
            ("20261102000000", SnapshotState.Good, 41));
        var taken = copies.Single(c => c.Name.Contains("20261206010000", StringComparison.Ordinal)).Name;

        var plan = DatabaseSnapshot.Settle(copies, taken);

        Assert.Equal(["20261206010000"], Stamps(plan.MarkGood));
        Assert.Equal(["20261101000000"], Stamps(plan.Drop));
        Assert.Equal(0, plan.Unknown);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Settling_keeps_the_two_good_copies_with_the_most_applied_and_a_tie_keeps_the_newer(string provider)
    {
        var plan = DatabaseSnapshot.Settle(Copies(provider,
            ("20260101000000", SnapshotState.Good, 40), ("20260201000000", SnapshotState.Good, 41),
            ("20260301000000", SnapshotState.Good, 41), ("20260401000000", SnapshotState.Good, 39)), taken: null);

        Assert.Empty(plan.MarkGood);
        Assert.Equal(["20260401000000", "20260101000000"], Stamps(plan.Drop));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void An_unknown_copy_is_never_reused_or_dropped_and_is_counted(string provider)
    {
        var copies = Copies(provider,
            ("20261206110000", SnapshotState.Unknown, 1), ("20200101000000", SnapshotState.Unknown, 2),
            ("20250101000000", SnapshotState.Good, 10), ("20250201000000", SnapshotState.Good, 11),
            ("20250301000000", SnapshotState.Good, 12));

        Assert.Equal(2, copies.Count(c => c.State == SnapshotState.Unknown));
        Assert.Null(DatabaseSnapshot.ToReuse(copies, Now));
        var plan = DatabaseSnapshot.Settle(copies, taken: null);
        Assert.Equal(["20250101000000"], Stamps(plan.Drop));
        Assert.Empty(plan.MarkGood);
        Assert.Equal(2, plan.Unknown);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Two_failed_starts_then_a_success_leave_exactly_the_copy_from_before_the_upgrade_now_good(string provider)
    {
        var before = Copies(provider, ("20261001000000", SnapshotState.Good, 36), ("20261101000000", SnapshotState.Good, 38));
        Assert.Null(DatabaseSnapshot.ToReuse(before, Now));

        var after = Copies(provider, ("20261001000000", SnapshotState.Good, 36), ("20261101000000", SnapshotState.Good, 38),
            ("20261206010000", SnapshotState.Pending, 40));
        var reused = DatabaseSnapshot.ToReuse(after, Now);
        Assert.Equal(["20261206010000"], Stamps([reused]));
        Assert.Equal(reused, DatabaseSnapshot.ToReuse(after, Now));

        var plan = DatabaseSnapshot.Settle(after, reused);
        Assert.Equal(["20261206010000"], Stamps(plan.MarkGood));
        Assert.Equal(["20261001000000"], Stamps(plan.Drop));
    }
}
