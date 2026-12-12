using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// A stretch of months with no data is worked out once (spec 2.4: with nothing allocated or spent, a category's Available is its
/// carry, never below zero, so every later month of the stretch is the same), so a calculation's cost follows its data months,
/// never the distance to the month asked for or to a far-dated row. No figure may change: every result is compared with
/// <see cref="CalculatorReference"/>, which works out every month, on invented budgets with gaps, a far-future month or both.
/// </summary>
public class EmptyStretchTests
{
    private static readonly YearMonth Last = new(2999, 12);

    public static TheoryData<int, int?, bool> Budgets()
    {
        var data = new TheoryData<int, int?, bool>();
        for (var seed = 1; seed <= 32; seed++) data.Add(seed, (seed % 4) switch { 0 => 2206, 1 => 2027, 2 => 2999, _ => null }, seed % 3 == 0);
        return data;
    }

    /// <summary>A random budget; with gaps, nothing at all in December 2026, March and April 2027 (the opening balance stays).</summary>
    private static Scenario Make(int seed, int? farYear, bool gaps)
    {
        var s = RandomBudgets.Make(seed, farYear is { } y ? new YearMonth(y, farYear == 2999 ? 12 : 3) : null);
        if (gaps)
        {
            var empty = new[] { new YearMonth(2026, 12), new YearMonth(2027, 3), new YearMonth(2027, 4) };
            s.Entries.RemoveAll(e => empty.Contains(YearMonth.From(e.Date)));
            s.Allocations.RemoveAll(a => empty.Contains(a.Month));
        }
        return s;
    }

    private static IEnumerable<(YearMonth From, YearMonth To)> Ranges(Scenario s)
    {
        var last = RandomBudgets.LastDataMonth(s);
        yield return (Scenario.Nov, Scenario.Feb);
        yield return (Scenario.Dec, Scenario.Dec);
        yield return (new YearMonth(2026, 6), last);
        yield return (last, last.AddMonths(30));
        yield return (new YearMonth(2027, 9), new YearMonth(2027, 9));
        yield return (Last, Last);
        yield return (new YearMonth(2025, 1), Last);
    }

    [Theory]
    [MemberData(nameof(Budgets))]
    public void Every_month_has_the_figures_working_out_every_month_gives(int seed, int? farYear, bool gaps)
    {
        var s = Make(seed, farYear, gaps);
        var inputs = s.Inputs();
        var prepared = BudgetCalculator.Prepare(inputs);
        foreach (var (from, to) in Ranges(s))
        {
            var result = prepared.Calculate(from, to);
            var expected = CalculatorReference.Calculate(inputs, from, to);
            RandomBudgets.AssertSame(expected, result);
            // Walking the months, and finding one, give the same months as reading them by place.
            Assert.Equal(Enumerable.Range(0, result.Months.Count).Select(i => result.Months[i]), result.Months);
            foreach (var m in new[] { from, to, from.AddMonths((to - from) / 2) })
            {
                Assert.Equal(expected.Month(m) with { Categories = [] }, result.Month(m) with { Categories = [] });
                Assert.Equal(expected.Month(m).Categories, result.Month(m).Categories);
            }
            Assert.Throws<KeyNotFoundException>(() => result.Month(to.Next));
        }
        Conservation.AssertHolds(inputs, prepared.Calculate(new YearMonth(2026, 6), RandomBudgets.LastDataMonth(s)));
    }

    [Theory]
    [MemberData(nameof(Budgets))]
    public void Every_category_s_history_reads_as_one_made_from_every_month(int seed, int? farYear, bool gaps)
    {
        var s = Make(seed, farYear, gaps);
        var inputs = s.Inputs();
        var prepared = BudgetCalculator.Prepare(inputs);
        var first = prepared.DataMonths.First;
        var (from, to) = (Scenario.Nov, RandomBudgets.LastDataMonth(s) > Scenario.Feb ? RandomBudgets.LastDataMonth(s) : Scenario.Feb);
        var result = prepared.Calculate(from, to);
        var expected = CalculatorReference.Calculate(inputs, from, to);
        var histories = NeedHistory.AllFrom(result, first);
        var months = Enumerable.Range(0, to - from + 1).Select(from.AddMonths).ToList();
        // A month inside every stretch the run has, and one month after it.
        var picks = months.Where((_, i) => i % 7 == 0 || i < 10).Append(to).ToList();
        foreach (var id in expected.Months[0].Categories.Select(c => c.CategoryId).Append(Guid.NewGuid()))
        {
            var actual = histories.TryGetValue(id, out var h) ? h : NeedHistory.From(result, id, first);
            var reference = Needs.HistoryReference.Eager(expected, id, first);
            Assert.Equal(reference.AllocatedFrom(from, to), actual.AllocatedFrom(from, to));
            foreach (var m in picks)
            {
                Assert.Equal(reference.CarryInto(m), actual.CarryInto(m));
                Assert.Equal(reference.AllocatedIn(m), actual.AllocatedIn(m));
                Assert.Equal(reference.AvailableIn(m), actual.AvailableIn(m));
            }
            // An allocation added in a month of a stretch carries forward through the rest of it as it does month by month.
            var added = months[Math.Min(months.Count - 1, 9)];
            var withAdd = actual.WithAllocationAdded(added, Money.FromCents(-12_345));
            var referenceAdd = Needs.HistoryReference.Eager(expected, id, first, (added, Money.FromCents(-12_345)));
            foreach (var m in picks)
            {
                Assert.Equal(referenceAdd.CarryInto(m), withAdd.CarryInto(m));
                Assert.Equal(referenceAdd.AvailableIn(m), withAdd.AvailableIn(m));
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => actual.CarryInto(to.Next));
        }
    }

    [Fact]
    public void A_range_whose_start_is_after_its_end_has_no_runs_even_inside_one_stretch()
    {
        // A far row leaves a long stretch with no data; two months inside it, given the wrong way round, are no range at all.
        var s = Make(1, 2206, true);
        var result = BudgetCalculator.Prepare(s.Inputs()).Calculate(Scenario.Nov, new YearMonth(2206, 12));
        Assert.Empty(result.Runs(new YearMonth(2100, 6), new YearMonth(2100, 3)));
        Assert.Empty(result.Runs(Scenario.Dec, Scenario.Nov));
    }

    [Theory]
    [MemberData(nameof(Budgets))]
    public void Walking_the_runs_finds_what_walking_every_month_finds(int seed, int? farYear, bool gaps)
    {
        // The budget read's walks (BudgetComputation): each category's lowest Available from a month on, the lowest Unallocated
        // over a range, and each category's first month holding money from today's month on (payment categories are hidden by it).
        var s = Make(seed, farYear, gaps);
        var inputs = s.Inputs();
        var prepared = BudgetCalculator.Prepare(inputs);
        var last = RandomBudgets.LastDataMonth(s);
        var end = new[] { last, Last }.Max();
        var result = prepared.Calculate(Scenario.Nov, end);
        var everyMonth = CalculatorReference.Calculate(inputs, Scenario.Nov, end).Months;
        foreach (var from in new[] { Scenario.Nov, Scenario.Dec, new YearMonth(2027, 5), new YearMonth(2027, 9), last, new YearMonth(2999, 1) })
        {
            var lowest = new Dictionary<Guid, Money>();
            foreach (var (m, _) in result.Runs(from, end))
                foreach (var row in m.Categories)
                    lowest[row.CategoryId] = lowest.TryGetValue(row.CategoryId, out var known) && known <= row.Available ? known : row.Available;
            var expected = everyMonth.Where(m => m.Month >= from).SelectMany(m => m.Categories)
                .GroupBy(c => c.CategoryId).ToDictionary(g => g.Key, g => g.Min(c => c.Available.Cents));
            Assert.Equal(expected, lowest.ToDictionary(x => x.Key, x => x.Value.Cents));

            foreach (var to in new[] { from, from.AddMonths(3), last > from ? last : from, end }.Select(m => m > end ? end : m))
            {
                Assert.Equal(everyMonth.Where(m => m.Month >= from && m.Month <= to).Min(m => m.Unallocated.Cents),
                    result.Runs(from, to).Min(r => r.First.Unallocated.Cents));
                // Each run's first month and last cover the range exactly, in order.
                var runs = result.Runs(from, to).ToList();
                Assert.Equal(from, runs[0].First.Month);
                Assert.Equal(to, runs[^1].Last);
                for (var i = 1; i < runs.Count; i++) Assert.Equal(runs[i - 1].Last.Next, runs[i].First.Month);
            }

            var firstHeld = new Dictionary<Guid, (YearMonth, long)>();
            foreach (var (m, _) in result.Runs(from, end))
                foreach (var row in m.Categories)
                    if (row.Available.Cents != 0) firstHeld.TryAdd(row.CategoryId, (m.Month, row.Available.Cents));
            var expectedHeld = new Dictionary<Guid, (YearMonth, long)>();
            foreach (var m in everyMonth.Where(m => m.Month >= from))
                foreach (var row in m.Categories)
                    if (row.Available.Cents != 0) expectedHeld.TryAdd(row.CategoryId, (m.Month, row.Available.Cents));
            Assert.Equal(expectedHeld, firstHeld);
        }
    }

    [Fact]
    public void A_stored_allocation_of_zero_or_allocations_adding_up_to_zero_make_no_data_month()
    {
        // Imports before December 2026 stored zero allocations. A month holds data only when it holds an allocation (or an
        // entry with a budget effect), and a zero is none: it must not move the first or last data month, or any figure.
        var s = RandomBudgets.Make(3);
        var plain = s.Inputs();
        s.Allocations.Add(new Allocation(new YearMonth(2026, 2), Scenario.Fuel, Money.Zero));
        s.Allocations.Add(new Allocation(new YearMonth(2206, 3), Scenario.Fuel, Money.Zero));
        s.Allocations.Add(new Allocation(new YearMonth(2207, 1), Scenario.Fuel, Scenario.D(40)));
        s.Allocations.Add(new Allocation(new YearMonth(2207, 1), Scenario.Fuel, Scenario.D(-40)));
        var withZeros = s.Inputs();

        Assert.Equal(BudgetCalculator.DataMonths(plain), BudgetCalculator.DataMonths(withZeros));
        RandomBudgets.AssertSame(BudgetCalculator.Calculate(plain, new YearMonth(2026, 1), Last), BudgetCalculator.Calculate(withZeros, new YearMonth(2026, 1), Last));
    }

    // ---- Cost ----

    [Fact]
    public void Asking_for_a_far_month_works_out_no_more_months_than_asking_for_a_near_one()
    {
        var inputs = RandomBudgets.Make(7).Inputs();
        var near = BudgetCalculator.Prepare(inputs);
        _ = near.Calculate(Scenario.Dec, Scenario.Dec);
        var far = BudgetCalculator.Prepare(inputs);
        _ = far.Calculate(Scenario.Dec, Last);

        // The data months and the empty stretches between them; and one stretch after them that reaches December 2999.
        Assert.Equal(StretchesOf(RandomBudgets.DataMonths(RandomBudgets.Make(7))), near.MonthsWorked);
        Assert.Equal(near.MonthsWorked + 1, far.MonthsWorked);
    }

    [Fact]
    public void One_far_dated_row_adds_one_stretch_and_one_month_however_far_away_it_is()
    {
        var plain = RandomBudgets.Make(7);
        var counts = new List<int>();
        foreach (var far in new[] { new YearMonth(2027, 9), new YearMonth(2206, 3), Last })
        {
            var s = RandomBudgets.Make(7);
            s.Allocate(far, Scenario.Groceries, 10);
            var prepared = BudgetCalculator.Prepare(s.Inputs());
            _ = prepared.Calculate(Scenario.Dec, Last);
            counts.Add(prepared.MonthsWorked);
        }
        var near = StretchesOf(RandomBudgets.DataMonths(plain));
        // The near ones, the empty stretch before the far month and the far month; then the stretch after it, unless it is the last.
        Assert.Equal([near + 3, near + 3, near + 2], counts);
    }

    /// <summary>The data months from the first to the last, and one stretch for each run of months between them with none.</summary>
    private static int StretchesOf(ISet<YearMonth> dataMonths)
    {
        var sorted = dataMonths.Order().ToList();
        return sorted.Count + sorted.Zip(sorted.Skip(1)).Count(p => p.Second - p.First > 1);
    }
}
