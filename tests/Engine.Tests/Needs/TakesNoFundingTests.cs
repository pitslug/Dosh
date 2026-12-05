using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// "Takes no funding" is one predicate on <see cref="Need"/> (<see cref="Need.TakesNoFunding"/>), read by
/// <see cref="Need.Underfunded(YearMonth, DayOfWeek, NeedHistory, Money)"/> and by <see cref="PeriodFunding"/>: only a
/// monthly buffer month whose target is below zero (a long month) takes no funding. Friday weeks: December 2026 has four
/// Fridays, January 2027 five. Budgets run through <see cref="Scenario.Run"/>, which checks conservation. Invented figures.
/// </summary>
public class TakesNoFundingTests
{
    private static Money Cents(long cents) => Money.FromCents(cents);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;

    private static BufferNeed TheBuffer => new([new WeeklyNeed(Cents(2_500))]);

    private static NeedHistory History() =>
        NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000).Run(Nov, Jan), Scenario.Fuel, Nov);

    [Fact]
    public void Only_a_buffer_month_whose_target_is_below_zero_takes_no_funding()
    {
        Assert.False(TheBuffer.TakesNoFunding(Dec, Friday)); // short month: BufferFor 8.33
        Assert.True(TheBuffer.TakesNoFunding(Jan, Friday));  // long month: BufferFor -16.67
    }

    [Fact]
    public void A_need_other_than_the_buffer_always_takes_funding_even_when_its_target_is_below_zero()
    {
        var bill = new BillNeed(Cents(10_000), new Schedule(new MonthlyOnDay(15)), new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1));
        foreach (var need in new Need[] { new WeeklyNeed(Cents(2_500)), new FortnightlyNeed(Cents(5_000)), new MonthlyNeed(Cents(10_000), NeedMode.SetAside), bill })
            foreach (var month in new[] { Dec, Jan })
                Assert.False(need.TakesNoFunding(month, Friday), $"{need.GetType().Name} in {month}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5_000)]
    [InlineData(-1_000_000)]
    public void A_month_that_takes_no_funding_is_never_underfunded_whatever_is_allocated(long allocated)
    {
        Assert.True(TheBuffer.TakesNoFunding(Jan, Friday));
        Assert.Equal(Money.Zero, TheBuffer.Underfunded(Jan, Friday, History(), Cents(allocated)));
    }

    [Fact]
    public void Funding_a_period_adds_nothing_to_a_month_that_takes_no_funding_and_the_shares_to_one_that_does()
    {
        // 100.00 in December, 50.00 taken back in January: January's allocation (-50.00) is below its target (-16.67), so only
        // the predicate keeps funding from adding 33.33 to a long month.
        var history = NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000)
            .Allocate(Dec, Scenario.Fuel, 100).Allocate(Jan, Scenario.Fuel, -50).Run(Nov, Jan), Scenario.Fuel, Nov);
        Assert.All(PeriodFunding.Through(TheBuffer, history, Jan, Jan.Last, Friday), p => Assert.Equal(Money.Zero, p.Add));
        Assert.All(PeriodFunding.PlanThrough(TheBuffer, history, Jan, Jan.Last, Friday), p => Assert.Equal(Money.Zero, p.Add));
        Assert.Equal(Money.Zero, TheBuffer.Underfunded(Jan, Friday, history, history.AllocatedIn(Jan)));
        Assert.Equal(Cents(833), PeriodFunding.Through(TheBuffer, History(), Dec, Dec.Last, Friday).Single().Add);
    }
}
