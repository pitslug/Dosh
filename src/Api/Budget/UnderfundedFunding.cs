namespace Budgeting.Api.Budget;

/// <summary>
/// Fund underfunded's plan (docs/SPEC.md 4.6): which leaves it tops up, in what order, and by how much from a purse. One
/// pure function that the write (<see cref="BudgetService"/>) and the read's <c>fund</c> figures both call, so the
/// figure the page shows is what the press does. The purse is a parameter: today Unallocated (<see cref="FromUnallocated"/>)
/// or unlimited (below zero by choice); later perhaps a category.
/// </summary>
public static class UnderfundedFunding
{
    /// <summary>One leaf that may be funded and its <c>underfundedCents</c> for the month.</summary>
    public readonly record struct Target(Guid CategoryId, long UnderfundedCents);

    /// <summary>What the purse funds, and every target not funded in full with the amount still missing.</summary>
    public sealed record FundingPlan(IReadOnlyList<FundedCategory> Funded, IReadOnlyList<FundedCategory> LeftShort)
    {
        public long TotalCents => Funded.Aggregate(0L, (sum, f) => checked(sum + f.AmountCents));
    }

    /// <summary>
    /// The leaves fund underfunded covers, in its order: critical first, then important, then flexible, and within a
    /// priority in display order. Hidden leaves (or line items of a hidden category) are skipped. With <paramref name="only"/>,
    /// only those leaves, or the line items of those categories. Leaves with nothing underfunded are left out.
    /// </summary>
    public static IReadOnlyList<Target> Targets(BudgetSnapshot snapshot, IReadOnlyDictionary<Guid, long> underfunded, IReadOnlySet<Guid>? only)
    {
        var targets = new List<Target>();
        // OrderBy is stable, so display order holds within each priority.
        foreach (var (leaf, hidden) in BudgetOrder.Leaves(snapshot).OrderBy(l => l.Leaf.Priority))
        {
            if (hidden) continue;
            if (only is not null && !only.Contains(leaf.Id) && !(leaf.ParentId is Guid p && only.Contains(p))) continue;
            var need = underfunded.GetValueOrDefault(leaf.Id);
            if (need > 0) targets.Add(new Target(leaf.Id, need));
        }
        return targets;
    }

    /// <summary>
    /// The default purse. Allocating in the month also comes off today's Unallocated, which already counts the viewed
    /// month's own cash overspending, so the money in hand is the smaller of the two, never below zero.
    /// </summary>
    public static long FromUnallocated(BudgetComputation computation) =>
        Math.Max(0, Math.Min(computation.MonthResult.Unallocated.Cents, computation.CurrentResult.Unallocated.Cents));

    /// <summary>
    /// Funds the targets in the order given from the purse, each up to its underfunded figure; the last may be partly
    /// funded. A null purse is unlimited: every target is funded in full and none is left short. A target with nothing
    /// underfunded is neither funded nor short.
    /// </summary>
    public static FundingPlan Plan(IEnumerable<Target> targets, long? purseCents)
    {
        var remaining = purseCents is long p ? Math.Max(0, p) : (long?)null;
        var funded = new List<FundedCategory>();
        var leftShort = new List<FundedCategory>();
        foreach (var t in targets)
        {
            if (t.UnderfundedCents <= 0) continue;
            var amount = remaining is long r ? Math.Min(t.UnderfundedCents, r) : t.UnderfundedCents;
            if (remaining is not null) remaining -= amount;
            if (amount > 0) funded.Add(new FundedCategory(t.CategoryId, amount));
            if (amount < t.UnderfundedCents) leftShort.Add(new FundedCategory(t.CategoryId, t.UnderfundedCents - amount));
        }
        return new FundingPlan(funded, leftShort);
    }
}
