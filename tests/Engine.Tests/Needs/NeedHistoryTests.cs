using Budgeting.Engine.Needs;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>SPEC 2.2: a need reads its category's history only from the engine run built for it.</summary>
public class NeedHistoryTests
{
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private static readonly YearMonth Oct = new(2026, 10);

    private static NeedHistory NovToJan() => new(
        firstDataMonth: Scenario.Nov,
        from: Scenario.Nov,
        carries: new[] { Money.Zero, Dollars(40), Money.FromCents(-1) },
        allocations: new[] { Dollars(140), Dollars(140), Dollars(280) });

    [Fact]
    public void Reads_the_carry_into_and_the_allocation_in_each_month_of_the_run()
    {
        var h = NovToJan();
        Assert.Equal(Money.Zero, h.CarryInto(Scenario.Nov));
        Assert.Equal(Dollars(40), h.CarryInto(Scenario.Dec));
        Assert.Equal(Dollars(280), h.AllocatedIn(Scenario.Jan));
        Assert.Equal(Dollars(560), h.AllocatedFrom(Scenario.Nov, Scenario.Jan));
        Assert.Equal(Dollars(140), h.AllocatedFrom(Scenario.Dec, Scenario.Dec));
    }

    [Fact]
    public void A_negative_carry_reads_as_zero()
    {
        Assert.Equal(Money.Zero, NovToJan().CarryInto(Scenario.Jan));
    }

    [Fact]
    public void An_empty_range_of_months_holds_nothing()
    {
        Assert.Equal(Money.Zero, NovToJan().AllocatedFrom(Scenario.Jan, Scenario.Dec));
    }

    [Fact]
    public void A_month_before_the_first_data_month_reads_zero()
    {
        var h = NovToJan();
        Assert.Equal(Money.Zero, h.CarryInto(Oct));
        Assert.Equal(Money.Zero, h.AllocatedIn(new YearMonth(2020, 1)));
        Assert.Equal(Dollars(140), h.AllocatedFrom(Oct, Scenario.Nov));
    }

    [Fact]
    public void A_month_after_the_run_throws_rather_than_reading_zero()
    {
        var h = NovToJan();
        Assert.Throws<ArgumentOutOfRangeException>(() => h.CarryInto(Scenario.Feb));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.AllocatedIn(Scenario.Feb));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.AllocatedFrom(Scenario.Dec, Scenario.Feb));
    }

    [Fact]
    public void A_data_month_before_the_run_throws_rather_than_reading_zero()
    {
        var h = new NeedHistory(Oct, Scenario.Nov, new[] { Money.Zero }, new[] { Money.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => h.CarryInto(Oct));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.AllocatedFrom(Oct, Scenario.Nov));
    }

    [Fact]
    public void An_empty_budget_reads_zero_before_the_run_and_throws_after_it()
    {
        var h = new NeedHistory(null, Scenario.Dec, new[] { Money.Zero }, new[] { Money.Zero });
        Assert.Equal(Money.Zero, h.CarryInto(Scenario.Nov));
        Assert.Equal(Money.Zero, h.AllocatedIn(Scenario.Dec));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.AllocatedIn(Scenario.Jan));
    }

    [Fact]
    public void Built_from_an_engine_run_it_carries_what_the_budget_calculated()
    {
        var s = new Scenario()
            .StartingBalance(Scenario.Cash, Scenario.Nov1, 1000)
            .Allocate(Scenario.Nov, Scenario.Fuel, 100)
            .Spend(Scenario.Cash, Scenario.Nov15, 30, Scenario.Fuel)
            .Allocate(Scenario.Dec, Scenario.Fuel, 50);
        var h = NeedHistory.From(s.Run(Scenario.Nov, Scenario.Jan), Scenario.Fuel, Scenario.Nov);
        Assert.Equal(Dollars(70), h.CarryInto(Scenario.Dec));
        Assert.Equal(Dollars(120), h.CarryInto(Scenario.Jan));
        Assert.Equal(Dollars(50), h.AllocatedIn(Scenario.Dec));
        Assert.Equal(Money.Zero, h.AllocatedIn(Scenario.Jan));
    }

    [Theory]
    [InlineData(3, null)]
    [InlineData(7, 2027)]
    [InlineData(11, 2062)]
    public void Every_categorys_history_built_in_one_pass_reads_as_its_own_history_from_the_run(int seed, int? farYear)
    {
        // One pass over the run for every category (BudgetComputation's histories), instead of one search of every month per
        // category, must give each category the same carries, allocations and Available figures.
        var s = RandomBudgets.Make(seed, farYear is { } y ? new YearMonth(y, 9) : null);
        var last = RandomBudgets.LastDataMonth(s);
        var result = s.Run(Scenario.Nov, last);
        var all = NeedHistory.AllFrom(result, Scenario.Nov);
        var ids = result.Months.SelectMany(m => m.Categories).Select(c => c.CategoryId).Distinct().ToList();
        Assert.Equal(ids.OrderBy(i => i), all.Keys.OrderBy(i => i));
        foreach (var id in ids)
        {
            var one = NeedHistory.From(result, id, Scenario.Nov);
            var shared = all[id];
            for (var m = new YearMonth(2026, 1); m <= last; m = m.Next)
            {
                Assert.Equal(one.CarryInto(m), shared.CarryInto(m));
                Assert.Equal(one.AllocatedIn(m), shared.AllocatedIn(m));
                Assert.Equal(one.AllocatedFrom(Scenario.Nov, m), shared.AllocatedFrom(Scenario.Nov, m));
            }
            var oneAdded = one.WithAllocationAdded(Scenario.Dec, Money.FromCents(-12_345));
            var sharedAdded = shared.WithAllocationAdded(Scenario.Dec, Money.FromCents(-12_345));
            for (var m = Scenario.Nov; m <= last; m = m.Next)
                Assert.Equal(oneAdded.CarryInto(m), sharedAdded.CarryInto(m));
        }
    }

    [Theory]
    [InlineData(0, 10_000, 3_000)]     // nothing changes in December, so January keeps its own carry of 30.00
    [InlineData(-4_000, 6_000, 6_000)] // December's carry falls to 60.00, and January's follows December's Available
    public void An_added_allocation_stops_working_forward_at_the_first_carry_it_leaves_unchanged(long add, long december, long january)
    {
        // A history made by hand whose January carry (30.00) does not follow December's Available (100.00): an added allocation
        // changes later carries only until one is left as it was, and every month after reads as before.
        var h = new NeedHistory(Scenario.Nov, Scenario.Nov,
            new[] { Money.Zero, Dollars(100), Dollars(30) }, new[] { Dollars(100), Money.Zero, Money.Zero }, new[] { Dollars(100), Dollars(100), Dollars(100) });
        var added = h.WithAllocationAdded(Scenario.Nov, Money.FromCents(add));
        Assert.Equal(Money.FromCents(december), added.CarryInto(Scenario.Dec));
        Assert.Equal(Money.FromCents(january), added.CarryInto(Scenario.Jan));
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(5, 2027)]
    [InlineData(9, 2062)]
    public void A_history_with_allocations_added_reads_in_every_month_as_one_worked_forward_at_once(int seed, int? farYear)
    {
        // WithAllocationAdded reads lazily (nothing copied; later carries worked out only as far as they are read). It must
        // read exactly as the history copied and worked forward at once, in every month, read in any order, added twice.
        var s = RandomBudgets.Make(seed, farYear is { } y ? new YearMonth(y, 9) : null);
        var last = RandomBudgets.LastDataMonth(s);
        var result = s.Run(Scenario.Nov, last);
        var months = Enumerable.Range(0, last - Scenario.Nov + 1).Select(Scenario.Nov.AddMonths).ToList();
        foreach (var id in new[] { Scenario.Groceries, Scenario.Fuel, Scenario.Power, Scenario.CardAPayment })
            foreach (var (month, add, second) in new[] { (Scenario.Nov, -12_345L, 5_000L), (Scenario.Dec, 40_000L, -90_000L), (Scenario.Feb, -500_000L, 1L) })
            {
                var lazy = NeedHistory.From(result, id, Scenario.Nov).WithAllocationAdded(month, Money.FromCents(add));
                var eager = HistoryReference.Eager(result, id, Scenario.Nov, (month, Money.FromCents(add)));
                var lazyTwice = lazy.WithAllocationAdded(month.Next, Money.FromCents(second));
                var eagerTwice = HistoryReference.Eager(result, id, Scenario.Nov, (month, Money.FromCents(add)), (month.Next, Money.FromCents(second)));
                // From the last month back first, then forward, so the order of reading changes nothing.
                foreach (var m in months.AsEnumerable().Reverse().Concat(months))
                {
                    Assert.Equal(eager.CarryInto(m), lazy.CarryInto(m));
                    Assert.Equal(eager.AllocatedIn(m), lazy.AllocatedIn(m));
                    Assert.Equal(eager.AvailableIn(m), lazy.AvailableIn(m));
                    Assert.Equal(eager.AllocatedFrom(Scenario.Nov, m), lazy.AllocatedFrom(Scenario.Nov, m));
                    Assert.Equal(eagerTwice.CarryInto(m), lazyTwice.CarryInto(m));
                    Assert.Equal(eagerTwice.AvailableIn(m), lazyTwice.AvailableIn(m));
                    Assert.Equal(eagerTwice.AllocatedIn(m), lazyTwice.AllocatedIn(m));
                }
            }
    }

    [Fact]
    public void Activity_before_a_day_is_the_lines_effects_in_that_month_dated_before_it()
    {
        // docs/SPEC.md 2.2 "The half-way date": the one dated figure a history holds, from the run's own preparation.
        var line = Scenario.Fuel;
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000)
            .Allocate(Scenario.Nov, line, 300)
            .Spend(Scenario.Cash, new DateOnly(2026, 11, 3), 20, line).Spend(Scenario.CardA, new DateOnly(2026, 11, 9), 30, line)
            .Refund(Scenario.Cash, new DateOnly(2026, 11, 10), 5, line).Spend(Scenario.Cash, new DateOnly(2026, 11, 3), 7, Scenario.Groceries)
            .Spend(Scenario.Cash, new DateOnly(2027, 4, 2), 1, Scenario.Groceries);
        var result = s.Run(Scenario.Nov, new YearMonth(2027, 4));
        var h = NeedHistory.From(result, line, Scenario.Nov);
        Assert.Equal(Money.Zero, h.ActivityBefore(new DateOnly(2026, 11, 3)));
        Assert.Equal(Dollars(-20), h.ActivityBefore(new DateOnly(2026, 11, 4)));
        Assert.Equal(Dollars(-50), h.ActivityBefore(new DateOnly(2026, 11, 10)));
        Assert.Equal(Dollars(-45), h.ActivityBefore(new DateOnly(2026, 11, 30)));
        // A month in a stretch with no data, and a month before the first data month, hold none.
        Assert.Equal(Money.Zero, h.ActivityBefore(new DateOnly(2027, 2, 20)));
        Assert.Equal(Money.Zero, h.ActivityBefore(new DateOnly(2026, 10, 20)));
        // An allocation added changes no activity; a history made by hand has none.
        Assert.Equal(Dollars(-45), h.WithAllocationAdded(Scenario.Nov, Dollars(10)).ActivityBefore(new DateOnly(2026, 11, 30)));
        Assert.Equal(Money.Zero, NovToJan().ActivityBefore(new DateOnly(2026, 11, 30)));
        // A month outside the run throws, as every figure does.
        Assert.Throws<ArgumentOutOfRangeException>(() => h.ActivityBefore(new DateOnly(2027, 5, 2)));
    }
}
