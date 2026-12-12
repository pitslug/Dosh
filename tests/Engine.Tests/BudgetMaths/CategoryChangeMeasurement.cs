using System.Diagnostics;
using Budgeting.Engine.BudgetMaths;
using Xunit.Abstractions;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Measures moving allocations with a category change when the months fail together: 120 past months of 300 categories, each
/// month moving cash spending, the first also moving card spending out of a category it left overspent. Times the verification
/// as it was (two whole calculations and two rendered strings per month tried) against the one-pass trials, and checks they
/// agree. Skipped unless CATEGORY_MOVES_MEASURE=1; asserts no timing.
/// </summary>
public sealed class CategoryChangeMeasurement(ITestOutputHelper output)
{
    [EngineMeasurementFact("CATEGORY_MOVES_MEASURE")]
    public void Measure_one_at_a_time_trials_over_120_months_of_300_categories()
    {
        const int months = 120;
        var s = new Scenario().Income(Cash, Nov1, 10_000_000);
        var extra = Enumerable.Range(0, 300).Select(i => Id(0x1000 + i)).ToList();
        s.Categories.AddRange(extra.Select(id => new Category(id, CategoryKind.Normal)));
        var changes = new List<ChangedTransaction>();
        var card = new LedgerEntry(Nov15, CardA, D(-80), Power);
        s.Entries.Add(card);
        changes.Add(new ChangedTransaction([card], [card with { CategoryId = Fuel }]));
        for (var i = 0; i < months; i++)
        {
            var m = Nov.AddMonths(i);
            s.Allocate(m, Groceries, 500).Allocate(m, Fuel, 500);
            foreach (var id in extra) s.Allocate(m, id, 10);
            var row = new LedgerEntry(new DateOnly(m.Year, m.Month, 10), Cash, D(-20), Groceries);
            s.Entries.Add(row);
            changes.Add(new ChangedTransaction([row], [row with { CategoryId = Fuel }]));
        }
        var untouched = CategoryChangeTrialTests.Untouched(s, changes);
        var proposal = CategoryChangeMoves.Propose(s.Accounts, s.Categories, changes, Nov.AddMonths(months));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        var (oldPlan, oldCalculations) = AsItWas(proposal, untouched);
        var oldTime = clock.Elapsed;
        var oldBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        clock.Restart();
        var plan = CategoryChangeMoves.Verify(proposal, untouched, out CategoryChangeMoves.VerifyCost cost);
        var newTime = clock.Elapsed;
        var newBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(oldPlan.LeftOut, plan.LeftOut);
        Assert.Equal(oldPlan.Shifts, plan.Shifts);
        output.WriteLine($"as it was: {oldCalculations} whole calculations, {oldTime.TotalMilliseconds:F0} ms, {oldBytes / 1_000_000.0:F0} MB");
        output.WriteLine($"one pass: {cost.Calculations} whole calculations and {cost.Months} months worked out, {newTime.TotalMilliseconds:F0} ms, {newBytes / 1_000_000.0:F0} MB");
    }

    /// <summary>The verification before December 2026, as it was written: two whole calculations and two rendered strings per trial.</summary>
    private static (MovesPlan Plan, int Calculations) AsItWas(MovesProposal proposal, BudgetInputs untouched)
    {
        var calculations = 0;
        var shifts = proposal.Shifts;
        var partial = new BudgetCalculator.Partial(untouched, proposal.Changes.SelectMany(c => c.Before.Concat(c.After)));
        var all = shifts.Keys.ToList();
        List<YearMonth> kept = [], leftOut = [];
        if (all.Count > 1 && Neutral(all.ToHashSet())) kept = all;
        else
            foreach (var month in all)
            {
                if (Neutral(kept.Append(month).ToHashSet())) kept.Add(month);
                else leftOut.Add(month);
            }
        return (new MovesPlan(kept.SelectMany(m => shifts[m].OrderBy(x => x.Key).Select(x => new AllocationShift(m, x.Key, x.Value))).ToList(), leftOut), calculations);

        bool Neutral(HashSet<YearMonth> months)
        {
            var moved = partial.With(Entries(proposal, new HashSet<YearMonth>()), months.SelectMany(m => proposal.Shifts[m].Select(x => new Allocation(m, x.Key, x.Value))).ToList());
            var asIfUnchanged = partial.With(Entries(proposal, months), []);
            var firsts = new[] { moved.DataMonths.First, asIfUnchanged.DataMonths.First }.OfType<YearMonth>().ToList();
            if (firsts.Count == 0) return true;
            var lasts = new[] { moved.DataMonths.Last, asIfUnchanged.DataMonths.Last }.OfType<YearMonth>().ToList();
            calculations += 2;
            return Render(moved.Calculate(firsts.Min(), lasts.Max())) == Render(asIfUnchanged.Calculate(firsts.Min(), lasts.Max()));
        }
    }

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

/// <summary>A measurement: skipped, and reported as skipped, unless its environment variable is "1".</summary>
public sealed class EngineMeasurementFactAttribute : FactAttribute
{
    public EngineMeasurementFactAttribute(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) != "1") Skip = $"A measurement; set {variable}=1 to run it.";
    }
}
