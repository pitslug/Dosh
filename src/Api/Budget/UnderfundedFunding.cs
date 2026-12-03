namespace Budgeting.Api.Budget;

/// <summary>
/// Fund underfunded's plan (docs/SPEC.md 4.6): which leaves it tops up, in what order, and by how much from a purse. One
/// pure function that the write (<see cref="BudgetService"/>) and the read's <c>fund</c> figures both call, so the
/// figure the page shows is what the press does. The purse is a parameter: Unallocated (<see cref="FromUnallocated"/>),
/// unlimited (below zero by choice), or a category's spare money (<see cref="FromCategory"/>), the category itself then
/// never a target.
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
    /// only those leaves, or the line items of those categories. Leaves with nothing underfunded are left out, and so is
    /// <paramref name="source"/>, the category the money comes from, whatever <paramref name="only"/> names.
    /// </summary>
    public static IReadOnlyList<Target> Targets(BudgetSnapshot snapshot, IReadOnlyDictionary<Guid, long> underfunded, IReadOnlySet<Guid>? only, Guid? source = null)
    {
        var targets = new List<Target>();
        // OrderBy is stable, so display order holds within each priority.
        foreach (var (leaf, hidden) in BudgetOrder.Leaves(snapshot).OrderBy(l => l.Leaf.Priority))
        {
            if (hidden || leaf.Id == source) continue;
            if (only is not null && !only.Contains(leaf.Id) && !(leaf.ParentId is Guid p && only.Contains(p))) continue;
            var need = underfunded.GetValueOrDefault(leaf.Id);
            if (need > 0) targets.Add(new Target(leaf.Id, need));
        }
        return targets;
    }

    /// <summary>
    /// The default purse: the lowest Unallocated of every month from the viewed month to today's month, never below zero
    /// (owner, 3 December 2026). Allocating in a past month comes off every month from it on, today's included, which
    /// already counts the viewed month's own cash overspending, so a month between can hold less than either end. (Until
    /// then it was the smaller of the two ends, which could leave a month between below zero.)
    /// </summary>
    public static long FromUnallocated(BudgetComputation computation) =>
        Math.Max(0, computation.LowestUnallocatedToToday().Cents);

    /// <summary>
    /// The purse when the money comes from a category: its spare money in the month (SPEC 2.2, "Spare"), zero for a
    /// category that is not a source. Taking it sends none of the category's months below zero and moves no Unallocated.
    /// </summary>
    public static long FromCategory(BudgetComputation computation, Guid categoryId) => computation.Spare(categoryId).Cents;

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
