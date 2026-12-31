using Budgeting.Engine;

namespace Budgeting.Api.Budget;

/// <summary>
/// The plan of fund underfunded and of fund until next pay (docs/SPEC.md 4.6): which leaves it tops up, in which months, in
/// what order, and by how much from a purse. One pure function that each write (<see cref="BudgetService"/>) and the read's
/// <c>fund</c> figures call, so the figure the page shows is what the press does. The purse is a parameter: Unallocated
/// (<see cref="FromUnallocated"/>, <see cref="FromUnallocatedUntilPay"/>), unlimited (below zero by choice), or a category's
/// spare money (<see cref="FromCategory"/>), the category itself then never a target.
/// </summary>
public static class UnderfundedFunding
{
    /// <summary>One leaf that may be funded, the month the money goes to and how much it would take there.</summary>
    public readonly record struct Target(Guid CategoryId, YearMonth Month, long Cents);

    /// <summary>What the purse gives one leaf in one month, or what that month is still missing.</summary>
    public readonly record struct FundedPart(Guid CategoryId, YearMonth Month, long AmountCents);

    /// <summary>
    /// What the purse funds and every target not funded in full with the amount still missing, per category and month
    /// (<see cref="FundedParts"/>, <see cref="ShortParts"/>) and per category, added up over its months in the order first funded
    /// (<see cref="Funded"/>, <see cref="LeftShort"/>).
    /// </summary>
    public sealed record FundingPlan(IReadOnlyList<FundedPart> FundedParts, IReadOnlyList<FundedPart> ShortParts)
    {
        public long TotalCents => FundedParts.Aggregate(0L, (sum, f) => checked(sum + f.AmountCents));

        public IReadOnlyList<FundedCategory> Funded => ByCategory(FundedParts);

        public IReadOnlyList<FundedCategory> LeftShort => ByCategory(ShortParts);

        private static List<FundedCategory> ByCategory(IReadOnlyList<FundedPart> parts) =>
            parts.GroupBy(p => p.CategoryId).Select(g => new FundedCategory(g.Key, g.Aggregate(0L, (sum, p) => checked(sum + p.AmountCents)))).ToList();
    }

    /// <summary>
    /// The leaves the funding covers, in its order: critical first, then critical savings, important and flexible, and within a priority
    /// in display order; within a leaf its months earliest first, as <paramref name="amounts"/> gives them. Hidden leaves (or line
    /// items of a hidden category) are skipped. With <paramref name="only"/>, only those leaves, or the line items of those
    /// categories. Months with nothing to take are left out, and so is <paramref name="source"/>, the category the money comes
    /// from, whatever <paramref name="only"/> names. The one loop both writes' targets come from.
    /// </summary>
    public static IReadOnlyList<Target> Targets(BudgetSnapshot snapshot, Func<Guid, IEnumerable<(YearMonth Month, long Cents)>> amounts,
        IReadOnlySet<Guid>? only, Guid? source = null)
    {
        var targets = new List<Target>();
        // OrderBy is stable, so display order holds within each priority.
        foreach (var (leaf, hidden) in BudgetOrder.Leaves(snapshot).OrderBy(l => l.Leaf.Priority))
        {
            if (hidden || leaf.Id == source) continue;
            if (only is not null && !only.Contains(leaf.Id) && !(leaf.ParentId is Guid p && only.Contains(p))) continue;
            foreach (var (month, cents) in amounts(leaf.Id).OrderBy(a => a.Month))
                if (cents > 0) targets.Add(new Target(leaf.Id, month, cents));
        }
        return targets;
    }

    /// <summary>Fund underfunded's targets: each leaf's <c>underfundedCents</c> for the viewed month.</summary>
    public static IReadOnlyList<Target> Targets(BudgetSnapshot snapshot, YearMonth month, IReadOnlyDictionary<Guid, long> underfunded,
        IReadOnlySet<Guid>? only, Guid? source = null) =>
        Targets(snapshot, id => [(month, underfunded.GetValueOrDefault(id))], only, source);

    /// <summary>
    /// Fund until next pay's targets (SPEC 2.3, 4.6): every visible leaf's parts through the day before the next pay
    /// (<see cref="BudgetComputation.UntilPayParts"/>), one per month reached. None when no next pay is offered.
    /// </summary>
    public static IReadOnlyList<Target> UntilPayTargets(BudgetComputation computation, Guid? source = null) =>
        Targets(computation.Snapshot, id => computation.UntilPayParts(id).Select(p => (p.Month, p.Add.Cents)), only: null, source);

    /// <summary>
    /// The default purse: the lowest Unallocated of every month from the viewed month to today's month, never below zero
    /// (owner, 3 December 2026). Allocating in a past month comes off every month from it on, today's included, which
    /// already counts the viewed month's own cash overspending, so a month between can hold less than either end. (Until
    /// then it was the smaller of the two ends, which could leave a month between below zero.)
    /// </summary>
    public static long FromUnallocated(BudgetComputation computation) =>
        Math.Max(0, computation.LowestUnallocatedToToday().Cents);

    /// <summary>
    /// Fund until next pay's default purse (SPEC 4.6): the lowest Unallocated of every month from the viewed month (today's)
    /// through the month of the period's last day, never below zero; zero when no next pay is offered. A later month's
    /// Unallocated nets this month's cash overspending (SPEC 2.4), so this can be lower than <see cref="FromUnallocated"/>.
    /// </summary>
    public static long FromUnallocatedUntilPay(BudgetComputation computation) =>
        computation.UntilPay is { } period ? Math.Max(0, computation.LowestUnallocated(computation.Month, YearMonth.From(period.Through)).Cents) : 0;

    /// <summary>
    /// The purse when the money comes from a category: its spare money in the month (SPEC 2.2, "Spare"), zero for a
    /// category that is not a source. Taking it sends none of the category's months below zero and moves no Unallocated.
    /// </summary>
    public static long FromCategory(BudgetComputation computation, Guid categoryId) => computation.Spare(categoryId).Cents;

    /// <summary>
    /// Funds the targets in the order given from the purse, each up to its figure; the last may be partly funded. A null
    /// purse is unlimited: every target is funded in full and none is left short. A target asking nothing is neither funded
    /// nor short.
    /// </summary>
    public static FundingPlan Plan(IEnumerable<Target> targets, long? purseCents)
    {
        var remaining = purseCents is long p ? Math.Max(0, p) : (long?)null;
        var funded = new List<FundedPart>();
        var leftShort = new List<FundedPart>();
        foreach (var t in targets)
        {
            if (t.Cents <= 0) continue;
            var amount = remaining is long r ? Math.Min(t.Cents, r) : t.Cents;
            if (remaining is not null) remaining -= amount;
            if (amount > 0) funded.Add(new FundedPart(t.CategoryId, t.Month, amount));
            if (amount < t.Cents) leftShort.Add(new FundedPart(t.CategoryId, t.Month, t.Cents - amount));
        }
        return new FundingPlan(funded, leftShort);
    }
}
