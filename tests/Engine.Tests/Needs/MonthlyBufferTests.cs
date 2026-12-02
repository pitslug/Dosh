using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;
using EngineAllocation = Budgeting.Engine.BudgetMaths.Allocation;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// The monthly buffer (SPEC 2.2, owner 2 December 2026). Friday weeks: December 2026 has four Fridays (4 to 25), January
/// 2027 five (1 to 29); 2027 holds 53. Weekly 25.00: Plan 108.33, base 100.00 in four-Friday months and 125.00 in five.
/// Fortnightly 120.00: Plan 260.00, base 240.00 and 300.00. Budgets run through <see cref="Scenario.Run"/>, which checks
/// conservation. Invented figures.
/// </summary>
public class MonthlyBufferTests
{
    private static Money Cents(long cents) => Money.FromCents(cents);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;
    private static readonly Guid Buffer = Scenario.Fuel;

    private static WeeklyNeed Weekly25 => new(Cents(2_500));
    private static FortnightlyNeed Fortnightly120 => new(Cents(12_000));
    private static BufferNeed TheBuffer => new([Weekly25, Fortnightly120]);

    // ---- What a month asks for or gives back ----

    [Fact]
    public void A_weekly_and_a_fortnightly_need_ask_the_buffer_for_28_33_in_a_four_Friday_month_and_give_back_56_67_in_a_five_Friday_month()
    {
        Assert.Equal(new BufferPart(Cents(10_833), Cents(10_000)), MonthlyBuffer.PartFor(Weekly25, Dec, Friday));
        Assert.Equal(new BufferPart(Cents(26_000), Cents(24_000)), MonthlyBuffer.PartFor(Fortnightly120, Dec, Friday));
        Assert.Equal(new BufferPart(Cents(10_833), Cents(12_500)), MonthlyBuffer.PartFor(Weekly25, Jan, Friday));
        Assert.Equal(new BufferPart(Cents(26_000), Cents(30_000)), MonthlyBuffer.PartFor(Fortnightly120, Jan, Friday));

        Assert.Equal(Cents(833 + 2_000), TheBuffer.BufferFor(Dec, Friday));
        Assert.Equal(Cents(-1_667 - 4_000), TheBuffer.BufferFor(Jan, Friday));
    }

    [Fact]
    public void A_fortnightly_part_rounds_its_Plan_half_away_from_zero_and_its_base_half_cent_up()
    {
        // 123.45 a fortnight: Plan 123.45 x 26 / 12 = 267.475, so 267.48; December 123.45 x 4 / 2 = 246.90; January
        // 123.45 x 5 / 2 = 308.625, so 308.63.
        var need = new FortnightlyNeed(Cents(12_345));
        Assert.Equal(new BufferPart(Cents(26_748), Cents(24_690)), MonthlyBuffer.PartFor(need, Dec, Friday));
        Assert.Equal(Cents(2_058), MonthlyBuffer.PartFor(need, Dec, Friday)!.Value.Difference);
        Assert.Equal(Cents(-4_115), MonthlyBuffer.PartFor(need, Jan, Friday)!.Value.Difference);
    }

    [Fact]
    public void A_year_with_53_Fridays_draws_one_week_more_than_it_puts_in()
    {
        // 2027 holds 53 Fridays: the buffer gives back 25.00 more than it asked for, plus the Plan's rounding (108.33 x 12
        // is 1,299.96, four cents short of 52 weeks).
        var buffer = new BufferNeed([Weekly25]);
        long Year(int year) => Enumerable.Range(1, 12).Sum(m => buffer.BufferFor(new YearMonth(year, m), Friday).Cents);
        Assert.Equal(-2_504, Year(2027));
        Assert.Equal(-4, Year(2026));
    }

    [Fact]
    public void Monthly_needs_needs_by_a_date_and_the_buffer_itself_are_not_counted()
    {
        var bill = new BillNeed(Cents(2_800), new Schedule(new MonthlyOnDay(15)), new DateOnly(2026, 11, 15), new DateOnly(2026, 12, 2));
        Assert.Null(MonthlyBuffer.PartFor(new MonthlyNeed(Cents(80_000)), Dec, Friday));
        Assert.Null(MonthlyBuffer.PartFor(bill, Dec, Friday));
        Assert.Null(MonthlyBuffer.PartFor(TheBuffer, Dec, Friday));

        var mixed = new BufferNeed([new MonthlyNeed(Cents(80_000)), bill, TheBuffer, Weekly25]);
        Assert.Equal(new BufferNeed([Weekly25]).BufferFor(Jan, Friday), mixed.BufferFor(Jan, Friday));
        Assert.Equal(Cents(-1_667), mixed.BufferFor(Jan, Friday));
    }

    // ---- Needed, Plan and what falls due ----

    [Fact]
    public void Its_Needed_is_the_short_months_difference_never_reduced_by_money_carried_in_and_zero_in_a_long_month()
    {
        // 500.00 allocated in November and unspent is carried into December: the buffer still asks its full 28.33.
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000);
        s.Allocations.Add(new EngineAllocation(Nov, Buffer, Cents(50_000)));
        var history = NeedHistory.From(s.Run(Nov, Jan), Buffer, Nov);
        Assert.Equal(Cents(50_000), history.CarryInto(Dec));

        Assert.Equal(Cents(2_833), TheBuffer.NeededForMonth(Dec, Friday, history));
        Assert.Equal(Money.Zero, TheBuffer.NeededForMonth(Jan, Friday, history));
    }

    [Fact]
    public void Its_Needed_reads_nothing_from_the_history_so_no_allocation_transaction_or_day_changes_it()
    {
        var empty = NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 10).Run(Nov, Jan), Buffer, Nov);
        var busy = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 10_000)
            .Allocate(Dec, Buffer, 2_000).Spend(Scenario.Cash, Scenario.Dec10, 300, Buffer);
        var full = NeedHistory.From(busy.Run(Nov, Jan), Buffer, Nov);
        foreach (var month in new[] { Nov, Dec, Jan })
            Assert.Equal(TheBuffer.NeededForMonth(month, Friday, empty), TheBuffer.NeededForMonth(month, Friday, full));
    }

    [Theory]
    [InlineData(Scale.Week)]
    [InlineData(Scale.Fortnight)]
    [InlineData(Scale.Month)]
    [InlineData(Scale.Year)]
    public void Its_Plan_figure_is_zero_and_nothing_falls_due(Scale scale)
    {
        Assert.Equal(Money.Zero, TheBuffer.PlanFigure(scale));
        Assert.Equal(Money.Zero, TheBuffer.DueInPeriod(ScaleMaths.PeriodFor(scale, new DateOnly(2026, 12, 2)), Friday));
    }

    [Fact]
    public void Funded_ahead_is_the_same_whether_or_not_the_buffer_holding_money_is_in_the_list()
    {
        var today = new DateOnly(2026, 12, 2);
        var groceries = new FundedAheadCategory(Cents(25_000), new WeeklyNeed(Cents(10_000)));
        var before = FundedAhead.Calculate(today, Friday, [groceries, new FundedAheadCategory(Cents(90_000), null)], Cents(5_000));
        var after = FundedAhead.Calculate(today, Friday, [groceries, new FundedAheadCategory(Cents(90_000), TheBuffer)], Cents(5_000));

        Assert.Equal(before.Overall, after.Overall);
        Assert.Equal(before.PerCategory, after.PerCategory);
        Assert.Null(after.PerCategory[1]);
    }

    [Fact]
    public void A_week_funds_the_buffers_share_of_Needed_through_the_weeks_end()
    {
        // Wednesday 2 December: Needed 28.33 in four shares 7.09, 7.08, 7.08, 7.08; the week holds Friday 4 December.
        var history = NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000).Run(Nov, Jan), Buffer, Nov);
        var today = new DateOnly(2026, 12, 2);
        Assert.Equal([new PeriodPart(Dec, Cents(709))], PeriodFunding.Through(TheBuffer, history, Dec, ScaleMaths.FundedThrough(Scale.Week, today), Friday));
        Assert.Equal([new PeriodPart(Dec, Cents(2_833))], PeriodFunding.Through(TheBuffer, history, Dec, ScaleMaths.FundedThrough(Scale.Month, today), Friday));
        Assert.Equal([new PeriodPart(Dec, Money.Zero)], PeriodFunding.PlanThrough(TheBuffer, history, Dec, ScaleMaths.FundedThrough(Scale.Month, today), Friday));
    }

    // ---- The allocation target: what funding aims at ----

    [Fact]
    public void Its_allocation_target_is_BufferFor_signed_while_every_other_needs_is_its_Needed()
    {
        var history = NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000).Run(Nov, Jan), Buffer, Nov);
        Assert.Equal(Cents(2_833), TheBuffer.AllocationTarget(Dec, Friday, history));
        Assert.Equal(Cents(-5_667), TheBuffer.AllocationTarget(Jan, Friday, history));
        Assert.Equal(Money.Zero, TheBuffer.NeededForMonth(Jan, Friday, history));
        Assert.Equal(Weekly25.NeededForMonth(Jan, Friday, history), Weekly25.AllocationTarget(Jan, Friday, history));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5_667)]
    [InlineData(-10_000)]
    [InlineData(500)]
    public void In_a_long_month_the_buffer_is_never_underfunded_whatever_is_allocated(long allocated)
    {
        var history = NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000).Run(Nov, Jan), Buffer, Nov);
        Assert.Equal(Money.Zero, TheBuffer.Underfunded(Jan, Friday, history, Cents(allocated)));
    }

    [Fact]
    public void In_a_short_month_the_buffer_is_underfunded_by_what_its_Needed_still_lacks()
    {
        var history = NeedHistory.From(new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000).Run(Nov, Jan), Buffer, Nov);
        Assert.Equal(Cents(1_833), TheBuffer.Underfunded(Dec, Friday, history, Cents(1_000)));
    }

    [Theory]
    [InlineData(Scale.Week)]
    [InlineData(Scale.Fortnight)]
    [InlineData(Scale.Month)]
    public void After_a_release_funding_a_period_to_Needed_or_to_Plan_adds_nothing(Scale scale)
    {
        // 100.00 held from December, January released to -56.67; viewed in January (reference 1 January).
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000);
        s.Allocations.Add(new EngineAllocation(Dec, Buffer, Cents(10_000)));
        s.Allocations.Add(new EngineAllocation(Jan, Buffer, Cents(-5_667)));
        var history = NeedHistory.From(s.Run(Nov, new YearMonth(2027, 2)), Buffer, Nov);
        var through = ScaleMaths.FundedThrough(scale, Jan.First);
        Assert.All(PeriodFunding.Through(TheBuffer, history, Jan, through, Friday), p => Assert.Equal(Money.Zero, p.Add));
        Assert.All(PeriodFunding.PlanThrough(TheBuffer, history, Jan, through, Friday), p => Assert.Equal(Money.Zero, p.Add));
    }

    [Fact]
    public void Two_buffers_counting_equal_needs_are_equal_and_others_are_not()
    {
        Assert.Equal(new BufferNeed([Weekly25, Fortnightly120]), new BufferNeed([Weekly25, Fortnightly120]));
        Assert.Equal(new BufferNeed([Weekly25]).GetHashCode(), new BufferNeed([Weekly25]).GetHashCode());
        Assert.NotEqual(new BufferNeed([Weekly25]), new BufferNeed([Fortnightly120]));
        Assert.NotEqual(new BufferNeed([Weekly25]), new BufferNeed([Weekly25, Weekly25]));
    }

    // ---- Release in a long month ----

    [Fact]
    public void Release_is_capped_by_the_lowest_Available_from_the_month_on_not_only_the_months_own()
    {
        // January holds 100.00, but a later month holds only 43.33 (April already released): January may release 43.33.
        Assert.Equal(new BufferRelease(Cents(4_333), Cents(-4_333)), TheBuffer.Release(Jan, Friday, Money.Zero, Cents(4_333)));
    }

    /// <summary>November's money, December's 28.33 funded and nothing spent, so January starts holding 28.33.</summary>
    private static Scenario FundedInDecember()
    {
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000);
        s.Allocations.Add(new EngineAllocation(Dec, Buffer, Cents(2_833)));
        return s;
    }

    [Fact]
    public void Release_gives_back_the_long_months_difference_and_pressing_it_again_gives_back_nothing()
    {
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000);
        s.Allocations.Add(new EngineAllocation(Dec, Buffer, Cents(10_000)));
        var jan = s.Run(Nov, Jan).Month(Jan).Categories.Single(c => c.CategoryId == Buffer);
        Assert.Equal(Cents(10_000), jan.Available);

        var first = TheBuffer.Release(Jan, Friday, jan.Allocated, jan.Available);
        Assert.Equal(new BufferRelease(Cents(5_667), Cents(-5_667)), first);

        s.Allocations.Add(new EngineAllocation(Jan, Buffer, first.SetTo));
        var after = s.Run(Nov, Jan).Month(Jan).Categories.Single(c => c.CategoryId == Buffer);
        Assert.Equal(Cents(10_000 - 5_667), after.Available);
        Assert.Equal(new BufferRelease(Money.Zero, Cents(-5_667)), TheBuffer.Release(Jan, Friday, after.Allocated, after.Available));
    }

    [Fact]
    public void Release_is_capped_so_the_buffers_Available_does_not_go_below_zero()
    {
        var s = FundedInDecember();
        var jan = s.Run(Nov, Jan).Month(Jan).Categories.Single(c => c.CategoryId == Buffer);
        Assert.Equal(Cents(2_833), jan.Available);

        var release = TheBuffer.Release(Jan, Friday, jan.Allocated, jan.Available);
        Assert.Equal(new BufferRelease(Cents(2_833), Cents(-2_833)), release);

        s.Allocations.Add(new EngineAllocation(Jan, Buffer, release.SetTo));
        var after = s.Run(Nov, Jan).Month(Jan).Categories.Single(c => c.CategoryId == Buffer);
        Assert.Equal(Money.Zero, after.Available);
        Assert.Equal(Money.Zero, TheBuffer.Release(Jan, Friday, after.Allocated, after.Available).Release);
    }

    [Fact]
    public void Nothing_is_released_in_a_short_month_or_when_the_buffer_holds_nothing()
    {
        Assert.Equal(new BufferRelease(Money.Zero, Cents(2_833)), TheBuffer.Release(Dec, Friday, Cents(2_833), Cents(9_000)));
        Assert.Equal(new BufferRelease(Money.Zero, Money.Zero), TheBuffer.Release(Jan, Friday, Money.Zero, Money.Zero));
        Assert.Equal(new BufferRelease(Money.Zero, Money.Zero), TheBuffer.Release(Jan, Friday, Money.Zero, Cents(-500)));
    }

    [Fact]
    public void A_bonus_allocated_by_hand_in_a_long_month_is_on_offer_to_release_again()
    {
        // Accepted, not solved (owner, 2 December 2026): the release target is BufferFor (-56.67), so 500.00 allocated by
        // hand to the buffer in January is offered back with the long month's difference, as far as Available allows.
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 1_000).Allocate(Jan, Buffer, 500);
        var jan = s.Run(Nov, Jan).Month(Jan).Categories.Single(c => c.CategoryId == Buffer);
        Assert.Equal(new BufferRelease(Cents(50_000), Money.Zero), TheBuffer.Release(Jan, Friday, jan.Allocated, jan.Available));

        s.Allocations.Add(new EngineAllocation(Dec, Buffer, Cents(10_000)));
        var withCarry = s.Run(Nov, Jan).Month(Jan).Categories.Single(c => c.CategoryId == Buffer);
        Assert.Equal(new BufferRelease(Cents(55_667), Cents(-5_667)), TheBuffer.Release(Jan, Friday, withCarry.Allocated, withCarry.Available));
    }

    // ---- The outlook ----

    [Fact]
    public void The_outlook_from_December_with_nothing_held_funds_short_months_releases_long_ones_and_finds_the_lowest()
    {
        // From December 2026, nothing allocated and nothing held: +28.33 in each four-Friday month, -56.67 in each
        // five-Friday month (January, April, July, October 2027).
        var outlook = TheBuffer.Outlook(Dec, Friday, Money.Zero, Money.Zero);
        long[] after = [2_833, -2_834, -1, 2_832, -2_835, -2, 2_831, -2_836, -3, 2_830, -2_837, -4];
        Assert.Equal(12, outlook.Months.Count);
        Assert.Equal(Enumerable.Range(0, 12).Select(k => Dec.AddMonths(k)), outlook.Months.Select(m => m.Month));
        Assert.Equal(after, outlook.Months.Select(m => m.HoldsAfter.Cents));
        Assert.Equal([false, true, false, false, true, false, false, true, false, false, true, false], outlook.Months.Select(m => m.IsLong));
        Assert.Equal((Cents(-2_837), new YearMonth(2027, 10)), (outlook.Lowest, outlook.LowestMonth));
    }

    [Fact]
    public void The_outlooks_first_month_is_only_what_is_still_to_happen_in_it()
    {
        // December with 10.00 of its 28.33 allocated and held: Fund buffer would still add 18.33.
        var december = TheBuffer.Outlook(Dec, Friday, Cents(1_000), Cents(1_000));
        Assert.Equal((Cents(1_833), Cents(2_833)), (december.Months[0].Change, december.Months[0].HoldsAfter));

        // January holding 28.33: release can take only 28.33 of the 56.67, so the buffer ends January at zero.
        var january = TheBuffer.Outlook(Jan, Friday, Money.Zero, Cents(2_833));
        Assert.Equal((Cents(-2_833), Money.Zero, true), (january.Months[0].Change, january.Months[0].HoldsAfter, january.Months[0].IsLong));
        Assert.Equal(Cents(2_833), january.Months[1].Change);

        // Once released, January has nothing left to happen.
        var released = TheBuffer.Outlook(Jan, Friday, Cents(-2_833), Money.Zero);
        Assert.Equal(Money.Zero, released.Months[0].Change);
    }

    [Fact]
    public void The_lowest_month_is_the_first_of_equal_lows()
    {
        var outlook = new BufferNeed([]).Outlook(Dec, Friday, Money.Zero, Cents(100));
        Assert.All(outlook.Months, m => Assert.Equal(Cents(100), m.HoldsAfter));
        Assert.Equal((Cents(100), Dec), (outlook.Lowest, outlook.LowestMonth));
    }
}
