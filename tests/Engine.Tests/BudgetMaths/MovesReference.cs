using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// The verification of moving allocations with a category change as it was before its trials were worked out from one
/// calculation (December 2026): every proposed month tried together, and when that fails each month tried oldest first with the
/// months kept so far, by two whole calculations whose every Unallocated and Available are compared. Every calculation here is
/// <see cref="CalculatorReference"/>'s, which works out every month. The reference for equivalence tests of
/// <see cref="CategoryChangeMoves"/>; never changed to match it.
/// </summary>
internal static class MovesReference
{
    public static MovesPlan Verify(MovesProposal proposal, BudgetInputs untouched, IReadOnlySet<YearMonth>? excluded = null)
    {
        proposal = proposal.Without(excluded ?? new HashSet<YearMonth>());
        if (proposal.IsEmpty) return new MovesPlan([], []);
        var shifts = proposal.Shifts;
        var all = shifts.Keys.ToList();
        List<YearMonth> kept = [], leftOut = [];
        if (all.Count > 1 && Neutral(untouched, proposal, all.ToHashSet())) kept = all;
        else
        {
            foreach (var month in all)
            {
                if (Neutral(untouched, proposal, kept.Append(month).ToHashSet())) kept.Add(month);
                else leftOut.Add(month);
            }
        }
        return new MovesPlan(
            kept.SelectMany(m => shifts[m].OrderBy(x => x.Key).Select(x => new AllocationShift(m, x.Key, x.Value))).ToList(),
            leftOut);
    }

    private static bool Neutral(BudgetInputs untouched, MovesProposal proposal, HashSet<YearMonth> months)
    {
        var moved = Inputs(untouched, Entries(proposal, new HashSet<YearMonth>()),
            months.SelectMany(m => proposal.Shifts[m].Select(x => new Allocation(m, x.Key, x.Value))));
        var asIfUnchanged = Inputs(untouched, Entries(proposal, months), []);
        var firsts = new[] { First(moved), First(asIfUnchanged) }.OfType<YearMonth>().ToList();
        if (firsts.Count == 0) return true;
        var lasts = new[] { Last(moved), Last(asIfUnchanged) }.OfType<YearMonth>().ToList();
        var (from, to) = (firsts.Min(), lasts.Max());
        return Render(CalculatorReference.Calculate(moved, from, to)) == Render(CalculatorReference.Calculate(asIfUnchanged, from, to));
    }

    /// <summary>The untouched budget with the entries and allocations added; allocations that net to zero are no row.</summary>
    private static BudgetInputs Inputs(BudgetInputs untouched, IEnumerable<LedgerEntry> entries, IEnumerable<Allocation> allocations) =>
        untouched with
        {
            Entries = untouched.Entries.Concat(entries).ToList(),
            Allocations = untouched.Allocations.Concat(allocations).GroupBy(a => (a.Month, a.CategoryId))
                .Select(g => new Allocation(g.Key.Month, g.Key.CategoryId, g.Aggregate(Money.Zero, (sum, a) => sum + a.Amount)))
                .Where(a => !a.Amount.IsZero).ToList(),
        };

    private static YearMonth? First(BudgetInputs inputs) => BudgetCalculator.DataMonths(inputs).First;
    private static YearMonth? Last(BudgetInputs inputs) => BudgetCalculator.DataMonths(inputs).Last;

    private static List<LedgerEntry> Entries(MovesProposal proposal, IReadOnlySet<YearMonth> reverted)
    {
        var entries = new List<LedgerEntry>();
        for (var i = 0; i < proposal.Changes.Count; i++)
        {
            bool Reverted(LedgerEntry e) => reverted.Contains(YearMonth.From(e.Date)) && proposal.Proposing.Contains((i, YearMonth.From(e.Date)));
            entries.AddRange(proposal.Changes[i].After.Where(e => !Reverted(e)));
            entries.AddRange(proposal.Changes[i].Before.Where(Reverted));
        }
        return entries;
    }

    private static string Render(BudgetResult result) => string.Join("\n", result.Months.Select(m =>
        $"{m.Month} {m.Unallocated.Cents} " + string.Join(" ", m.Categories.OrderBy(c => c.CategoryId).Select(c => $"{c.CategoryId}:{c.Available.Cents}"))));
}
