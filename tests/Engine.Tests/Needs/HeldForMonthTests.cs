using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// Funding is judged on what the category holds for the month (carried in + allocated), not on the month's allocation
/// alone (owner, 3 December 2026, SPEC 2.2): Underfunded = max(0, Needed - allocated - surplus), where the surplus is the
/// counted money carried in beyond what the need asks for. Needed itself is unchanged. Friday weeks: December 2026 has
/// four Fridays. Every budget runs through <see cref="Scenario.Run"/>, which checks conservation. Invented figures.
/// </summary>
public class HeldForMonthTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Line = Scenario.Fuel;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;

    /// <summary>November's allocation is carried into December untouched; December's may be negative (money moved out).</summary>
    private static Scenario Budget(long november, long december)
    {
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 10_000);
        if (november != 0) s.Allocate(Nov, Line, november);
        if (december != 0) s.Allocate(Dec, Line, december);
        return s;
    }

    private static NeedHistory History(Scenario s) => NeedHistory.From(s.Run(Nov, Jan), Line, Nov);

    private static Money UnderfundedInDecember(Need need, Scenario s)
    {
        var history = History(s);
        return need.Underfunded(Dec, Friday, history, history.AllocatedIn(Dec));
    }

    private static long FundDecember(Need need, Scenario s, DateOnly today, Scale scale) =>
        PeriodFunding.Through(need, History(s), Dec, ScaleMaths.FundedThrough(scale, today), Friday).Sum(p => p.Add.Cents);

    // ---- 1. Carried in far above the month figure, some taken out: still held, so nothing is short ----

    [Theory]
    [InlineData(0, -580)] // 25.00 a week: 100.00 in December; 700.00 carried in, 580.00 taken out, 120.00 held
    [InlineData(1, -400)] // 120.00 a fortnight: 240.00; 300.00 held
    [InlineData(2, -600)] // 80.00 a month; 100.00 held
    [InlineData(0, -600)] // exactly the month figure held
    public void A_top_up_need_holding_its_month_figure_after_money_is_moved_out_is_not_underfunded(int kind, long december)
    {
        var s = Budget(700, december);
        var need = TopUp(kind);
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, History(s)));
        Assert.Equal(Money.Zero, UnderfundedInDecember(need, s));
    }

    // ---- 2. Taking out more than the surplus: short by exactly what is missing ----

    [Theory]
    [InlineData(0, -650, 50)]  // holds 50.00 against 100.00
    [InlineData(1, -500, 40)]  // holds 200.00 against 240.00
    [InlineData(2, -650, 30)]  // holds 50.00 against 80.00
    [InlineData(0, -700, 100)] // holds nothing
    public void A_top_up_need_with_more_taken_out_than_its_surplus_is_short_by_the_month_figure_less_what_it_holds(int kind, long december, long short_)
    {
        var s = Budget(700, december);
        Assert.Equal(Dollars(short_), UnderfundedInDecember(TopUp(kind), s));
    }

    private static Need TopUp(int kind) => kind switch
    {
        0 => new WeeklyNeed(Dollars(25)),
        1 => new FortnightlyNeed(Dollars(120)),
        _ => new MonthlyNeed(Dollars(80)),
    };

    // ---- 3. The ordinary case is as it was ----

    [Theory]
    [InlineData(60, 0, 40)]
    [InlineData(60, 30, 10)]
    [InlineData(60, 50, 0)]
    [InlineData(0, 0, 100)]
    [InlineData(0, 40, 60)]
    [InlineData(0, -20, 120)] // nothing carried in, so no surplus: money taken out is short
    [InlineData(100, -10, 10)] // carried in exactly the month figure: no surplus
    public void With_carry_no_more_than_the_month_figure_Underfunded_is_Needed_less_allocated(long november, long december, long short_)
    {
        var s = Budget(november, december);
        var need = new WeeklyNeed(Dollars(25));
        var history = History(s);
        Assert.Equal(Dollars(short_), UnderfundedInDecember(need, s));
        Assert.Equal(Need.Underfunded(need.NeededForMonth(Dec, Friday, history), Dollars(december)), UnderfundedInDecember(need, s));
    }

    [Theory]
    [InlineData(1, 200, 30, 10)]  // 120.00 a fortnight: 240.00 in December; 200.00 carried in, 30.00 allocated
    [InlineData(1, 240, -10, 10)] // carried in exactly the month figure: no surplus
    [InlineData(1, 0, -20, 260)]  // nothing carried in: money taken out is short
    [InlineData(2, 50, 20, 10)]   // 80.00 a month; 50.00 carried in, 20.00 allocated
    [InlineData(2, 80, -10, 10)]
    [InlineData(2, 0, -20, 100)]
    public void With_carry_no_more_than_the_month_figure_a_fortnightly_or_monthly_need_is_short_by_Needed_less_allocated(int kind, long november, long december, long short_)
    {
        var s = Budget(november, december);
        var need = TopUp(kind);
        var history = History(s);
        Assert.Equal(Dollars(short_), UnderfundedInDecember(need, s));
        Assert.Equal(Need.Underfunded(need.NeededForMonth(Dec, Friday, history), Dollars(december)), UnderfundedInDecember(need, s));
    }

    // ---- 4. Set aside never counts money carried in ----

    [Fact]
    public void Set_aside_with_money_taken_out_is_short_by_the_figure_less_allocated_whatever_is_carried_in()
    {
        var s = Budget(700, -580);
        Assert.Equal(Dollars(680), UnderfundedInDecember(new WeeklyNeed(Dollars(25), NeedMode.SetAside), s));
        Assert.Equal(Dollars(660), UnderfundedInDecember(new MonthlyNeed(Dollars(80), NeedMode.SetAside), s));
    }

    // ---- 5. A need by a date whose cycle is over-covered ----

    /// <summary>28.00 by the 15th, counting from 15 December: nothing falls due in November.</summary>
    private static BillNeed Streaming(NeedMode mode = NeedMode.TopUp) =>
        new(Dollars(28), new Schedule(new MonthlyOnDay(15)), D(2026, 12, 15), D(2026, 12, 9), mode);

    [Theory]
    [InlineData(-60, 0)]  // 100.00 carried in, 60.00 out: 40.00 held towards 28.00
    [InlineData(-72, 0)]  // exactly 28.00 held
    [InlineData(-80, 8)]  // 20.00 held
    public void A_need_by_a_date_over_covered_at_its_cycles_start_is_short_only_by_what_was_taken_beyond_the_surplus(long december, long short_)
    {
        var s = Budget(100, december);
        var need = Streaming();
        var c = need.CycleFor(Dec, History(s))!;
        Assert.Equal((Dollars(28), Dollars(100)), (c.Target, c.Counted));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, History(s)));
        Assert.Equal(Dollars(short_), UnderfundedInDecember(need, s));
    }

    [Fact]
    public void A_need_by_a_date_set_aside_counts_nothing_carried_in_so_money_taken_out_is_short()
    {
        // Add every month: Counted is only this cycle's earlier allocations (none), so Needed is 28.00 and the 60.00 out is short.
        Assert.Equal(Dollars(88), UnderfundedInDecember(Streaming(NeedMode.SetAside), Budget(100, -60)));
    }

    [Theory]
    [InlineData(-150, 0)] // 300.00 carried in against two dates of 50.00: 150.00 held towards 100.00
    [InlineData(-200, 0)]
    [InlineData(-250, 50)]
    public void A_need_by_a_date_with_two_dates_in_the_month_judges_the_surplus_against_both(long december, long short_)
    {
        // 50.00 every second Friday from 4 December: 4 and 18 December, so the cycle's target is 100.00.
        var need = new BillNeed(Dollars(50), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), D(2026, 12, 9));
        var s = Budget(300, december);
        var c = need.CycleFor(Dec, History(s))!;
        Assert.Equal((2, Dollars(100), Dollars(300)), (c.DueCount, c.Target, c.Counted));
        Assert.Equal(Dollars(short_), UnderfundedInDecember(need, s));
    }

    [Theory]
    [InlineData(-100, 0)]
    [InlineData(-180, 0)]
    [InlineData(-200, 20)]
    public void A_need_by_a_date_over_a_long_cycle_counts_the_cycles_earlier_allocations_as_its_surplus(long december, long short_)
    {
        // 420.00 a quarter by 19 January: the cycle is November to January, and 600.00 went in in November.
        var need = new BillNeed(Dollars(420), new Schedule(new MonthlyOnDay(19, 3, Jan)), D(2026, 10, 19), D(2026, 12, 9));
        var s = Budget(600, december);
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, History(s)));
        Assert.Equal(Dollars(short_), UnderfundedInDecember(need, s));
    }

    // ---- 5b. A need by a date in a month with no cycle asks for nothing, so all it carries in is surplus ----

    /// <summary>28.00 by the 15th, counting from 15 January 2027: December is in no cycle (its first cycle is January alone).</summary>
    private static BillNeed StartsInJanuary(NeedMode mode) =>
        new(Dollars(28), new Schedule(new MonthlyOnDay(15)), D(2027, 1, 15), D(2026, 12, 9), mode);

    [Theory]
    [InlineData(NeedMode.TopUp, 100, -60, 0)]   // 100.00 carried in, 60.00 out: 40.00 held towards nothing
    [InlineData(NeedMode.TopUp, 100, -100, 0)]  // everything carried in taken out
    [InlineData(NeedMode.TopUp, 100, -130, 30)] // 30.00 more taken out than was carried in
    [InlineData(NeedMode.TopUp, 0, -20, 20)]    // nothing carried in
    [InlineData(NeedMode.TopUp, 100, 0, 0)]
    [InlineData(NeedMode.SetAside, 100, -60, 0)] // nothing is set aside when nothing is asked
    [InlineData(NeedMode.SetAside, 100, -130, 30)]
    public void A_need_by_a_date_in_a_month_with_no_cycle_is_short_only_by_what_is_taken_out_beyond_what_was_carried_in(NeedMode mode, long november, long december, long short_)
    {
        var need = StartsInJanuary(mode);
        var s = Budget(november, december);
        var history = History(s);
        Assert.Null(need.CycleFor(Dec, history));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, history));
        Assert.Equal(-Dollars(november), need.AllocationTarget(Dec, Friday, history));
        Assert.Equal(Dollars(short_), UnderfundedInDecember(need, s));
    }

    [Theory]
    [InlineData(Scale.Week)]
    [InlineData(Scale.Fortnight)]
    [InlineData(Scale.Month)]
    [InlineData(Scale.Year)]
    public void Funding_a_need_by_a_date_in_a_month_with_no_cycle_adds_only_what_was_taken_out_beyond_what_was_carried_in(Scale scale)
    {
        var today = D(2026, 12, 9);
        foreach (var mode in new[] { NeedMode.TopUp, NeedMode.SetAside })
        {
            var need = StartsInJanuary(mode);
            Assert.Equal(0, FundDecember(need, Budget(100, -60), today, scale));
            Assert.Equal(3_000, FundDecember(need, Budget(100, -130), today, scale));
            Assert.Equal(0, FundDecember(need, Budget(100, -100), today, scale));
            Assert.Equal(0, PeriodFunding.PlanThrough(need, History(Budget(100, -60)), Dec, ScaleMaths.FundedThrough(scale, today), Friday).Sum(p => p.Add.Cents));
        }
    }

    // ---- 6. Funding follows the same rule ----

    [Theory]
    [InlineData(Scale.Week)]
    [InlineData(Scale.Fortnight)]
    [InlineData(Scale.Month)]
    [InlineData(Scale.Year)]
    public void Funding_a_period_adds_nothing_while_the_month_figure_is_still_held(Scale scale)
    {
        Assert.Equal(0, FundDecember(new WeeklyNeed(Dollars(25)), Budget(700, -580), D(2026, 12, 9), scale));
        Assert.Equal(0, FundDecember(Streaming(), Budget(100, -60), D(2026, 12, 9), scale));
    }

    [Theory]
    [InlineData(Scale.Week)]
    [InlineData(Scale.Fortnight)]
    [InlineData(Scale.Month)]
    [InlineData(Scale.Year)]
    public void Funding_a_period_with_more_taken_out_than_the_surplus_adds_exactly_the_shortfall_and_then_nothing(Scale scale)
    {
        var today = D(2026, 12, 9);
        foreach (var (need, november, december, short_) in new (Need, long, long, long)[]
        {
            (new WeeklyNeed(Dollars(25)), 700, -650, 50),
            (new FortnightlyNeed(Dollars(120)), 700, -500, 40),
            (new MonthlyNeed(Dollars(80)), 700, -650, 30),
            (Streaming(), 100, -80, 8),
        })
        {
            Assert.Equal(short_ * 100, FundDecember(need, Budget(november, december), today, scale));
            var after = Budget(november, december + short_);
            Assert.Equal(0, FundDecember(need, after, today, scale));
            Assert.Equal(Money.Zero, UnderfundedInDecember(need, after));
        }
    }

    [Theory]
    [InlineData(-650, 5_000, 1_000)] // December short by 50.00; January then holds 100.00 against 125.00 and asks 25.00
    [InlineData(-580, 0, 200)]       // December still held; January holds 120.00 and asks 5.00
    public void A_fortnight_crossing_a_month_end_after_a_month_whose_target_is_below_zero_adds_the_shortfall_then_Januarys_shares(long december, long decemberAdd, long januaryAdd)
    {
        // Monday 28 December 2026: the fortnight runs to Sunday 10 January 2027 and holds two of January's five Fridays. 25.00 a
        // week, top up; 700.00 carried into December, so its target is -600.00. January reads the history after December's add.
        var parts = PeriodFunding.Through(new WeeklyNeed(Dollars(25)), History(Budget(700, december)), Dec,
            ScaleMaths.FundedThrough(Scale.Fortnight, D(2026, 12, 28)), Friday);
        Assert.Equal(new[] { new PeriodPart(Dec, Money.FromCents(decemberAdd)), new PeriodPart(Jan, Money.FromCents(januaryAdd)) }, parts);
    }

    // ---- 7. Fund to Plan counts money held beyond the whole month's Need (owner, 3 December 2026) ----

    private static IReadOnlyList<PeriodPart> PlanDecember(Need need, Scenario s, DateOnly today, Scale scale) =>
        PeriodFunding.PlanThrough(need, History(s), Dec, ScaleMaths.FundedThrough(scale, today), Friday);

    [Theory]
    [InlineData(-580, 8_834)]  // -491.66 less -580.00 allocated
    [InlineData(-650, 15_834)] // -491.66 less -650.00 allocated
    [InlineData(-400, 0)]      // allocated -400.00 is already above -491.66
    [InlineData(0, 0)]         // nothing moved out: the surplus already pays more than the Plan
    public void Fund_to_Plan_is_reduced_by_money_held_beyond_the_whole_months_Need(long december, long add)
    {
        // 25.00 a week: 100.00 in December, Plan 108.33, funded as 108.34 (owner, 3 December 2026); 700.00 carried in, so
        // 600.00 is held beyond the month's Need and Fund to Plan aims the month's allocation at 108.34 - 600.00 = -491.66, as
        // a whole whatever the period.
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month, Scale.Year })
            Assert.Equal(new[] { new PeriodPart(Dec, Money.FromCents(add)) }, PlanDecember(new WeeklyNeed(Dollars(25)), Budget(700, december), D(2026, 12, 9), scale));
    }

    [Theory]
    [InlineData(-580)]
    [InlineData(-650)]
    public void After_Fund_to_Plan_with_a_surplus_a_second_press_adds_nothing(long december)
    {
        var s = Budget(700, december);
        var need = new WeeklyNeed(Dollars(25));
        var add = PlanDecember(need, s, D(2026, 12, 9), Scale.Month).Single().Add;
        s.Allocations.Add(new Budgeting.Engine.BudgetMaths.Allocation(Dec, Line, add));
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month })
            Assert.Equal(Money.Zero, PlanDecember(need, s, D(2026, 12, 9), scale).Single().Add);
        // It holds the month's Need plus the Plan as funded: 100.00 + 108.34.
        Assert.Equal(Money.FromCents(20_834), History(s).CarryInto(Jan));
        Assert.Equal(Money.Zero, UnderfundedInDecember(need, s));
    }

    [Theory]
    [InlineData(1, -500, 30_000)] // 120.00 a fortnight: 240.00 in December, Plan 260.00; surplus 460.00, so L = -200.00
    [InlineData(2, -650, 11_000)] // 80.00 a month: Plan 80.00; surplus 620.00, so L = -540.00
    public void Fund_to_Plan_counts_the_surplus_for_fortnightly_and_monthly_needs_too(int kind, long december, long add)
    {
        Assert.Equal(add, PlanDecember(TopUp(kind), Budget(700, december), D(2026, 12, 9), Scale.Month).Sum(p => p.Add.Cents));
    }

    [Theory]
    [InlineData(60, 0)]
    [InlineData(60, 30)]
    [InlineData(0, 0)]
    [InlineData(0, -20)]
    [InlineData(100, -10)] // carried in exactly the month figure: no surplus
    [InlineData(100, 0)]
    public void With_carry_no_more_than_the_month_figure_Fund_to_Plan_is_the_Plan_shares_less_allocated_as_before(long november, long december)
    {
        var need = new WeeklyNeed(Dollars(25));
        foreach (var today in new[] { D(2026, 12, 2), D(2026, 12, 9), D(2026, 12, 16), D(2026, 12, 23) })
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month })
        {
            var through = ScaleMaths.FundedThrough(scale, today);
            // The Plan rounded up for funding (owner, 3 December 2026): 108.34, where 108.33 is shown.
            var share = ScaleMaths.MonthShareInPeriod(Money.FromCents(10_834), Dec, new DatePeriod(Dec.First, through < Dec.Last ? through : Dec.Last), Friday);
            var expected = (share - Dollars(december)).ClampToZero();
            Assert.Equal(expected, PlanDecember(need, Budget(november, december), today, scale).First().Add);
        }
    }

    [Fact]
    public void Set_aside_Fund_to_Plan_still_counts_nothing_carried_in()
    {
        // Set aside never counts what is carried in, so there is no surplus: 108.34 + 580.00.
        Assert.Equal(68_834, PlanDecember(new WeeklyNeed(Dollars(25), NeedMode.SetAside), Budget(700, -580), D(2026, 12, 9), Scale.Month).Sum(p => p.Add.Cents));
    }

    [Fact]
    public void Weekly_presses_to_Plan_with_a_small_surplus_add_up_to_the_Plan_less_the_surplus()
    {
        // 150.00 carried in: 50.00 beyond December's 100.00, so the month aims at 108.34 - 50.00 = 58.34. The funded Plan's
        // weekly shares are 27.09, 27.09, 27.08, 27.08: the first two weeks take theirs, the third only what is left.
        var s = Budget(150, 0);
        var need = new WeeklyNeed(Dollars(25));
        var adds = new List<long>();
        foreach (var today in new[] { D(2026, 12, 2), D(2026, 12, 9), D(2026, 12, 16), D(2026, 12, 23) })
        {
            var add = PlanDecember(need, s, today, Scale.Week).Single().Add;
            adds.Add(add.Cents);
            if (!add.IsZero) s.Allocations.Add(new Budgeting.Engine.BudgetMaths.Allocation(Dec, Line, add));
        }
        Assert.Equal(new long[] { 2_709, 2_709, 416, 0 }, adds);
        Assert.Equal(5_834, adds.Sum());
    }

    [Fact]
    public void Fund_to_Plan_over_a_month_end_reads_Januarys_surplus_after_Decembers_add()
    {
        // Monday 28 December 2026, fortnight to Sunday 10 January 2027 (two of January's five Fridays). December adds 88.34,
        // so 208.34 carries into January against its 125.00: 83.34 beyond it, and January aims at 108.34 - 83.34 = 25.00,
        // below its two Plan shares of 43.34. Read before December's add, January would carry 120.00 and take 43.34.
        var parts = PeriodFunding.PlanThrough(new WeeklyNeed(Dollars(25)), History(Budget(700, -580)), Dec,
            ScaleMaths.FundedThrough(Scale.Fortnight, D(2026, 12, 28)), Friday);
        Assert.Equal(new[] { new PeriodPart(Dec, Money.FromCents(8_834)), new PeriodPart(Jan, Money.FromCents(2_500)) }, parts);
    }

    [Fact]
    public void Weekly_presses_still_add_up_to_the_month_figure()
    {
        var s = Budget(0, 0);
        var need = new WeeklyNeed(Dollars(25));
        var total = 0L;
        foreach (var today in new[] { D(2026, 12, 2), D(2026, 12, 9), D(2026, 12, 16), D(2026, 12, 23) })
        {
            var add = FundDecember(need, s, today, Scale.Week);
            total += add;
            if (add != 0) s.Allocations.Add(new Budgeting.Engine.BudgetMaths.Allocation(Dec, Line, Money.FromCents(add)));
        }
        Assert.Equal(10_000, total);
    }
}
