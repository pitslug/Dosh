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
}
