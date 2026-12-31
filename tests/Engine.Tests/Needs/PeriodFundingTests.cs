using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;
using EngineAllocation = Budgeting.Engine.BudgetMaths.Allocation;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// SPEC 2.3, "Funding a period": what "Fund this week", "Fund this fortnight" and "Fund this month" add, worked examples a
/// to i. Friday weeks: December 2026 has four Fridays (4 to 25), January 2027 five (1 to 29). Every budget runs through
/// <see cref="Scenario.Run"/>, which checks conservation. Invented figures.
/// </summary>
public class PeriodFundingTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Cents(long cents) => Money.FromCents(cents);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Line = Scenario.Fuel;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;

    /// <summary>A budget whose first data month is November, with money in the bank and nothing on the line.</summary>
    private static Scenario Budget() => new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 10_000);

    /// <summary>Allocates an amount in cents to the line in a month.</summary>
    private static Scenario Alloc(Scenario s, YearMonth month, long cents)
    {
        s.Allocations.Add(new EngineAllocation(month, Line, Cents(cents)));
        return s;
    }

    private static NeedHistory History(Scenario s, YearMonth to = default)
    {
        var first = s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Min();
        return NeedHistory.From(s.Run(first, to == default ? Jan : to), Line, first);
    }

    /// <summary>The parts for the period of the scale holding today, viewed in today's month, as the budget read works them out.</summary>
    private static IReadOnlyList<PeriodPart> Fund(Need need, NeedHistory history, DateOnly today, Scale scale) =>
        PeriodFunding.Through(need, history, YearMonth.From(today), ScaleMaths.FundedThrough(scale, today), Friday);

    private static long Total(IReadOnlyList<PeriodPart> parts) => parts.Sum(p => p.Add.Cents);

    private static void AssertFigures(Need need, NeedHistory history, DateOnly today, long week, long fortnight, long month)
    {
        Assert.Equal((week, fortnight, month), (
            Total(Fund(need, history, today, Scale.Week)),
            Total(Fund(need, history, today, Scale.Fortnight)),
            Total(Fund(need, history, today, Scale.Month))));
        Assert.Equal(month, Total(Fund(need, history, today, Scale.Year)));
    }

    private static BillNeed Netflix(DateOnly today) => new(Cents(2_800), new Schedule(new MonthlyOnDay(15)), D(2026, 11, 15), today);

    // ---- The funding date ----

    [Fact]
    public void Week_and_fortnight_fund_through_the_end_of_the_period_and_month_and_year_through_the_months_last_day()
    {
        var today = D(2026, 12, 2);
        Assert.Equal(D(2026, 12, 6), ScaleMaths.FundedThrough(Scale.Week, today));
        Assert.Equal(D(2026, 12, 13), ScaleMaths.FundedThrough(Scale.Fortnight, today));
        Assert.Equal(D(2026, 12, 31), ScaleMaths.FundedThrough(Scale.Month, today));
        Assert.Equal(D(2026, 12, 31), ScaleMaths.FundedThrough(Scale.Year, today));
        Assert.Equal(D(2027, 1, 10), ScaleMaths.FundedThrough(Scale.Fortnight, D(2026, 12, 28)));
    }

    // ---- a: 25.00 a week ----

    [Theory]
    [InlineData(2, 0, 2_500, 5_000, 10_000)]
    [InlineData(2, 5_000, 0, 0, 5_000)]
    [InlineData(7, 5_000, 0, 2_500, 5_000)]
    [InlineData(14, 5_000, 2_500, 5_000, 5_000)]
    public void A_weekly_25_in_a_four_week_month_funds_a_share_a_week_and_reads_zero_once_the_period_is_funded(int day, long allocated, long week, long fortnight, long month)
    {
        var s = Budget();
        if (allocated != 0) Alloc(s, Dec, allocated);
        AssertFigures(new WeeklyNeed(Cents(2_500)), History(s), D(2026, 12, day), week, fortnight, month);
    }

    [Fact]
    public void A_week_that_starts_in_the_month_before_funds_nothing_in_it()
    {
        // Wednesday 2 December: the week runs from Monday 30 November. November is short of its Needed, but it is behind.
        var parts = Fund(new WeeklyNeed(Cents(2_500)), History(Budget()), D(2026, 12, 2), Scale.Week);
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(2_500)) }, parts);
    }

    // ---- b: 400.00 a fortnight in a five-week month ----

    [Fact]
    public void A_fortnightly_400_in_a_five_week_month_funds_200_a_week()
    {
        var history = History(Budget());
        var need = new FortnightlyNeed(Cents(40_000));
        Assert.Equal(Cents(100_000), need.NeededForMonth(Jan, Friday, history));
        AssertFigures(need, history, D(2027, 1, 1), 20_000, 40_000, 100_000);
        Assert.Equal(new[] { Jan }, Fund(need, history, D(2027, 1, 1), Scale.Fortnight).Select(p => p.Month));
    }

    // ---- c: 80.00 a month ----

    [Fact]
    public void A_monthly_80_funds_weekly_shares()
    {
        var history = History(Budget());
        AssertFigures(new MonthlyNeed(Cents(8_000)), history, D(2026, 12, 2), 2_000, 4_000, 8_000);
        AssertFigures(new MonthlyNeed(Cents(8_000)), history, D(2027, 1, 1), 1_600, 3_200, 8_000);
    }

    // ---- d: 28.00 by the 15th ----

    [Theory]
    [InlineData(2, 0, 700, 1_400, 2_800)]
    [InlineData(7, 700, 700, 2_100, 2_100)]
    [InlineData(14, 0, 2_800, 2_800, 2_800)]
    [InlineData(14, 1_400, 1_400, 1_400, 1_400)]
    [InlineData(16, 0, 2_800, 2_800, 2_800)]
    [InlineData(21, 2_800, 0, 0, 0)]
    public void Netflix_funds_even_shares_before_the_week_of_the_15th_and_all_of_28_in_it(int day, long allocated, long week, long fortnight, long month)
    {
        var s = Budget();
        if (allocated != 0) Alloc(s, Dec, allocated);
        var today = D(2026, 12, day);
        AssertFigures(Netflix(today), History(s), today, week, fortnight, month);
    }

    [Fact]
    public void The_week_button_catches_up_from_the_months_first_day()
    {
        // Monday 7 December, nothing allocated: the button funds through Sunday 13 December, two shares of 7.00, not
        // 28.00 spread over the three weeks left.
        var today = D(2026, 12, 7);
        Assert.Equal(1_400, Total(Fund(Netflix(today), History(Budget()), today, Scale.Week)));
    }

    // ---- e: a yearly need by a date months away ----

    [Fact]
    public void A_yearly_780_due_in_June_funds_Decembers_figure_in_even_weekly_shares()
    {
        // The budget begins in December; the cycle runs July 2026 to June 2027, seven months from December.
        var s = new Scenario().StartingBalance(Scenario.Cash, D(2026, 12, 1), 10_000);
        var today = D(2026, 12, 2);
        var need = new BillNeed(Cents(78_000), new Schedule(new MonthlyOnDay(15, 12, new YearMonth(2027, 6))), D(2027, 6, 15), today);
        var history = History(s);
        Assert.Equal(Cents(11_143), need.NeededForMonth(Dec, Friday, history));
        AssertFigures(need, history, today, 2_786, 5_572, 11_143);
    }

    // ---- f: top up with the month already covered ----

    [Fact]
    public void Top_up_with_money_carried_in_that_covers_the_month_funds_nothing()
    {
        var history = History(Budget().Allocate(Nov, Line, 100));
        var need = new MonthlyNeed(Cents(8_000));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, history));
        AssertFigures(need, history, D(2026, 12, 2), 0, 0, 0);
    }

    // ---- g: a period over a month end ----

    [Fact]
    public void A_fortnight_over_the_month_end_funds_both_months_each_capped_by_its_own_Needed()
    {
        var history = History(Budget().Allocate(Dec, Line, 50));
        var need = new WeeklyNeed(Cents(2_500), NeedMode.SetAside);
        var today = D(2026, 12, 28);

        Assert.Equal(new[] { new PeriodPart(Dec, Cents(5_000)), new PeriodPart(Jan, Cents(2_500)) }, Fund(need, history, today, Scale.Week));
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(5_000)), new PeriodPart(Jan, Cents(5_000)) }, Fund(need, history, today, Scale.Fortnight));
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(5_000)) }, Fund(need, history, today, Scale.Month));
    }

    [Fact]
    public void The_second_month_reads_the_first_months_add_so_top_up_money_added_to_December_and_unspent_is_counted_in_January()
    {
        var need = new MonthlyNeed(Cents(8_000));
        var today = D(2026, 12, 28);

        // Nothing spent in December: the 80.00 added is carried into January, which then needs nothing.
        var unspent = Fund(need, History(Budget()), today, Scale.Fortnight);
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(8_000)), new PeriodPart(Jan, Money.Zero) }, unspent);

        // 60.00 spent: 20.00 carries in, January needs 60.00, and its shares through 10 January are 12.00 and 12.00.
        var spent = Fund(need, History(Budget().Spend(Scenario.Cash, D(2026, 12, 10), 60, Line)), today, Scale.Fortnight);
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(8_000)), new PeriodPart(Jan, Cents(2_400)) }, spent);
    }

    // ---- h: allocated above the target ----

    [Fact]
    public void A_category_allocated_above_the_target_adds_nothing_and_never_takes_away()
    {
        var history = History(Budget().Allocate(Dec, Line, 60));
        AssertFigures(new WeeklyNeed(Cents(2_500)), history, D(2026, 12, 2), 0, 0, 4_000);
    }

    // ---- At Month and Year: Fund to Needed exactly ----

    public static TheoryData<int, int> KindsAndBudgets()
    {
        var data = new TheoryData<int, int>();
        for (var kind = 0; kind < 6; kind++)
            for (var budget = 0; budget < 6; budget++) data.Add(kind, budget);
        return data;
    }

    private static Need Kind(int kind, DateOnly today) => kind switch
    {
        0 => new WeeklyNeed(Cents(2_500)),
        1 => new FortnightlyNeed(Cents(40_000), NeedMode.SetAside),
        2 => new MonthlyNeed(Cents(8_000)),
        3 => Netflix(today),
        4 => new BillNeed(Cents(42_000), new Schedule(new MonthlyOnDay(19, 3, Jan)), D(2026, 10, 19), today),
        _ => new BillNeed(Cents(150_000), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), today, NeedMode.SetAside),
    };

    private static Scenario BudgetNumbered(int budget) => budget switch
    {
        0 => Budget(),
        1 => Budget().Allocate(Nov, Line, 100).Spend(Scenario.Cash, D(2026, 11, 20), 30, Line),
        2 => Budget().Allocate(Dec, Line, 17),
        // Money carried in far above the month and some moved out: within the surplus, then beyond it (SPEC 2.2).
        4 => Budget().Allocate(Nov, Line, 700).Allocate(Dec, Line, -580),
        5 => Budget().Allocate(Nov, Line, 700).Allocate(Dec, Line, -690),
        _ => Budget().Allocate(Nov, Line, 140).Allocate(Dec, Line, 9_000).Spend(Scenario.Cash, D(2026, 12, 3), 200, Line),
    };

    [Theory]
    [MemberData(nameof(KindsAndBudgets))]
    public void At_Month_and_Year_the_figure_is_exactly_what_Fund_to_Needed_adds_for_every_kind(int kind, int budget)
    {
        var today = D(2026, 12, 9);
        var need = Kind(kind, today);
        var history = History(BudgetNumbered(budget));
        var underfunded = need.Underfunded(Dec, Friday, history, history.AllocatedIn(Dec));
        foreach (var scale in new[] { Scale.Month, Scale.Year })
            Assert.Equal(new[] { new PeriodPart(Dec, underfunded) }, Fund(need, history, today, scale));
    }

    [Theory]
    [MemberData(nameof(KindsAndBudgets))]
    public void After_its_parts_are_allocated_the_button_reads_zero_and_no_month_goes_above_its_Needed(int kind, int budget)
    {
        foreach (var today in new[] { D(2026, 12, 9), D(2026, 12, 28), D(2026, 12, 30) })
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month })
        {
            var s = BudgetNumbered(budget);
            var need = Kind(kind, today);
            var parts = Fund(need, History(s), today, scale);
            Assert.All(parts, p => Assert.False(p.Add.IsNegative));
            foreach (var part in parts.Where(p => !p.Add.IsZero)) Alloc(s, part.Month, part.Add.Cents);

            var after = History(s);
            Assert.Equal(0, Total(Fund(need, after, today, scale)));
            foreach (var part in parts.Where(p => !p.Add.IsZero))
                Assert.True(after.AllocatedIn(part.Month) <= Money.Max(need.NeededForMonth(part.Month, Friday, after), History(BudgetNumbered(budget)).AllocatedIn(part.Month)),
                    $"{part.Month} was funded above its Needed.");
        }
    }

    // ---- Money carried in is spread, not counted against the month's last weeks (owner, 2 December 2026) ----

    [Fact]
    public void Top_up_with_part_of_the_month_carried_in_spreads_what_is_still_missing_over_the_weeks()
    {
        // 60.00 carried in leaves December needing 40.00: 10.00 a week, never the 25.00 that falls due.
        var history = History(Budget().Allocate(Nov, Line, 60));
        AssertFigures(new WeeklyNeed(Cents(2_500)), history, D(2026, 12, 2), 1_000, 2_000, 4_000);
    }

    [Fact]
    public void Weekly_25_top_up_with_12_carried_into_a_five_Friday_month_Needed_takes_off_the_carry_and_Plan_does_not()
    {
        // January 2027: Needed 125.00 - 12.00 = 113.00, shares of 22.60. Fund to Plan funds the Plan rounded up, 108.34 (owner,
        // 3 December 2026), the 12.00 carried in being within the month figure, shares of 21.67, 21.67, 21.67, 21.67 and 21.66.
        // Nothing allocated in January; today Friday 1 January, whose week holds January's first Friday.
        var history = History(Alloc(Budget(), Dec, 1_200));
        var need = new WeeklyNeed(Cents(2_500));
        var today = D(2027, 1, 1);
        Assert.Equal(Cents(1_200), history.CarryInto(Jan));
        Assert.Equal(Cents(11_300), need.NeededForMonth(Jan, Friday, history));

        AssertFigures(need, history, today, 2_260, 4_520, 11_300);
        Assert.Equal((2_167L, 4_334L, 10_834L), (
            Total(Plan(need, history, today, Scale.Week)),
            Total(Plan(need, history, today, Scale.Fortnight)),
            Total(Plan(need, history, today, Scale.Month))));
    }

    // ---- Fund to Plan ----

    private static IReadOnlyList<PeriodPart> Plan(Need need, NeedHistory history, DateOnly today, Scale scale) =>
        PeriodFunding.PlanThrough(need, history, YearMonth.From(today), ScaleMaths.FundedThrough(scale, today), Friday);

    private static void AssertPlan(Need need, NeedHistory history, DateOnly today, long week, long fortnight, long month)
    {
        Assert.Equal((week, fortnight, month), (
            Total(Plan(need, history, today, Scale.Week)),
            Total(Plan(need, history, today, Scale.Fortnight)),
            Total(Plan(need, history, today, Scale.Month))));
        Assert.Equal(month, Total(Plan(need, history, today, Scale.Year)));
    }

    [Fact]
    public void Plan_funds_the_yearly_average_in_weekly_shares_and_is_not_capped_by_Needed()
    {
        // 25.00 a week is 108.33 a month on average (the Plan shown); funding rounds it up to 108.34 (owner, 3 December 2026).
        // December needs 100.00. Shares 27.09, 27.09, 27.08, 27.08.
        AssertPlan(new WeeklyNeed(Cents(2_500)), History(Budget()), D(2026, 12, 2), 2_709, 5_418, 10_834);
        Assert.Equal(Cents(10_833), new WeeklyNeed(Cents(2_500)).PlanFigure(Scale.Month));
        // With December's 100.00 Needed allocated, Fund to Plan adds the 8.34 above it.
        AssertPlan(new WeeklyNeed(Cents(2_500)), History(Budget().Allocate(Dec, Line, 100)), D(2026, 12, 2), 0, 0, 834);
    }

    public static TheoryData<int> BudgetsForDates() => new() { 0, 1, 2, 3, 4, 5 };

    [Theory]
    [MemberData(nameof(BudgetsForDates))]
    public void For_a_need_by_a_date_Fund_to_Plan_is_Fund_to_Needed(int budget)
    {
        foreach (var today in new[] { D(2026, 12, 2), D(2026, 12, 14), D(2026, 12, 28) })
        foreach (var kind in new[] { 3, 4, 5 })
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month, Scale.Year })
        {
            var need = Kind(kind, today);
            var history = History(BudgetNumbered(budget));
            Assert.Equal(Fund(need, history, today, scale), Plan(need, history, today, scale));
        }
    }

    [Fact]
    public void A_need_by_a_date_already_funded_adds_nothing_to_Needed_or_to_Plan()
    {
        var today = D(2026, 12, 14);
        var history = History(Budget().Allocate(Dec, Line, 28));
        AssertFigures(Netflix(today), history, today, 0, 0, 0);
        AssertPlan(Netflix(today), history, today, 0, 0, 0);
    }

    [Fact]
    public void A_cycle_joined_part_way_adds_Neededs_share_to_Needed_and_to_Plan()
    {
        // 780.00 a year by 15 June, budget begun in December: the cycle began in July, so December asks 111.43, not the
        // 65.00 average, in shares of 27.86, 27.86, 27.86 and 27.85.
        var today = D(2026, 12, 2);
        var need = new BillNeed(Cents(78_000), new Schedule(new MonthlyOnDay(15, 12, new YearMonth(2027, 6))), D(2027, 6, 15), today);
        var history = History(new Scenario().StartingBalance(Scenario.Cash, D(2026, 12, 1), 10_000));
        AssertFigures(need, history, today, 2_786, 5_572, 11_143);
        AssertPlan(need, history, today, 2_786, 5_572, 11_143);
    }

    [Fact]
    public void Plan_over_a_month_end_funds_both_months_each_to_its_own_Plan_share()
    {
        var history = History(Budget().Allocate(Dec, Line, 50));
        var need = new WeeklyNeed(Cents(2_500), NeedMode.SetAside);
        var today = D(2026, 12, 28);
        // December to its whole Plan rounded up (108.34 - 50.00); January's 108.34 in shares of 21.67, 21.67, 21.67, 21.67, 21.66.
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(5_834)), new PeriodPart(Jan, Cents(2_167)) }, Plan(need, history, today, Scale.Week));
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(5_834)), new PeriodPart(Jan, Cents(4_334)) }, Plan(need, history, today, Scale.Fortnight));
    }

    [Fact]
    public void Plan_is_not_reduced_by_money_carried_in_within_the_month_figure_so_the_second_month_takes_its_own_Plan_share()
    {
        // Monthly 80.00, top up, Monday 28 December: December to 80.00 and January's shares of 16.00 through 10 January,
        // although December's unspent 80.00 will carry in. (Fund to Needed adds nothing to January here.)
        var need = new MonthlyNeed(Cents(8_000));
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(8_000)), new PeriodPart(Jan, Cents(3_200)) },
            Plan(need, History(Budget()), D(2026, 12, 28), Scale.Fortnight));
        AssertPlan(new WeeklyNeed(Cents(2_500)), History(Budget().Allocate(Nov, Line, 60)), D(2026, 12, 2), 2_709, 5_418, 10_834);
    }

    /// <summary>Presses Fund to Plan for the week holding each day, viewed in the month, allocating each add before the next press.</summary>
    private static long[] PressPlanEachWeek(Need need, Scenario s, YearMonth month, Money endsOn, params DateOnly[] days)
    {
        var adds = new List<long>();
        foreach (var today in days)
        {
            var part = Assert.Single(PeriodFunding.PlanThrough(need, History(s), month, ScaleMaths.FundedThrough(Scale.Week, today), Friday));
            Assert.Equal(month, part.Month);
            adds.Add(part.Add.Cents);
            if (!part.Add.IsZero) Alloc(s, month, part.Add.Cents);
        }
        Assert.Equal(endsOn, History(s).AllocatedIn(month));
        return adds.ToArray();
    }

    [Fact]
    public void Fund_to_Plan_pressed_every_week_of_a_four_Friday_month_ends_exactly_on_the_Plan_month_figure_rounded_up()
    {
        // 25.00 a week: Plan 108.33, funded as 108.34 (owner, 3 December 2026), in shares of 27.09, 27.09, 27.08, 27.08
        // (Fridays 4, 11, 18 and 25 December).
        var adds = PressPlanEachWeek(new WeeklyNeed(Cents(2_500)), Budget(), Dec, Cents(10_834), D(2026, 12, 2), D(2026, 12, 9), D(2026, 12, 16), D(2026, 12, 23));
        Assert.Equal(new long[] { 2_709, 2_709, 2_708, 2_708 }, adds);
    }

    [Fact]
    public void Fund_to_Plan_pressed_every_week_of_a_five_Friday_month_ends_exactly_on_the_Plan_month_figure_rounded_up()
    {
        // January 2027: 108.34 in shares of 21.67, 21.67, 21.67, 21.67, 21.66 (Fridays 1, 8, 15, 22 and 29).
        var adds = PressPlanEachWeek(new WeeklyNeed(Cents(2_500)), Budget(), Jan, Cents(10_834), D(2027, 1, 1), D(2027, 1, 6), D(2027, 1, 13), D(2027, 1, 20), D(2027, 1, 27));
        Assert.Equal(new long[] { 2_167, 2_167, 2_167, 2_167, 2_166 }, adds);
    }

    [Fact]
    public void Fund_to_Plan_rounds_a_weekly_or_fortnightly_Plan_up_and_funds_a_monthly_need_its_amount()
    {
        // 100.03 a fortnight: 2,600.78 a year, 216.731... a month, shown 216.73 and funded 216.74. 1.00 a week: 52.00 a year,
        // 4.333... a month, shown 4.33 and funded 4.34. 100.00 a fortnight divides to 216.666..., which both round to 216.67.
        // A monthly need funds its amount. Viewed in December with nothing allocated or carried in.
        static long PlanMonth(Need need) => Total(PeriodFunding.PlanThrough(need, History(Budget()), Dec, Dec.Last, Friday));
        Assert.Equal((21_674L, Cents(21_673)), (PlanMonth(new FortnightlyNeed(Cents(10_003))), new FortnightlyNeed(Cents(10_003)).PlanFigure(Scale.Month)));
        Assert.Equal((434L, Cents(433)), (PlanMonth(new WeeklyNeed(Cents(100))), new WeeklyNeed(Cents(100)).PlanFigure(Scale.Month)));
        Assert.Equal((21_667L, Cents(21_667)), (PlanMonth(new FortnightlyNeed(Cents(10_000))), new FortnightlyNeed(Cents(10_000)).PlanFigure(Scale.Month)));
        Assert.Equal(8_000, PlanMonth(new MonthlyNeed(Cents(8_000))));
    }

    // ---- A need by a date, a period over the month end, and a December with no cycle ----

    /// <summary>28.00 by the 15th, counting from 15 January 2027: December 2026 is in no cycle and asks for nothing.</summary>
    private static BillNeed FromMidJanuary(DateOnly today) => new(Cents(2_800), new Schedule(new MonthlyOnDay(15)), D(2027, 1, 15), today);

    [Fact]
    public void A_fortnight_over_the_month_end_puts_back_what_a_no_cycle_December_lost_beyond_its_carry_then_funds_Januarys_shares()
    {
        // 100.00 carried into December, 130.00 moved out: December's target is -100.00, so the fortnight adds 30.00. January
        // then has nothing carried in (December ends at 0.00) and needs 28.00: two of its five shares of 5.60 through
        // Sunday 10 January, 11.20.
        var today = D(2026, 12, 28);
        var history = History(Budget().Allocate(Nov, Line, 100).Allocate(Dec, Line, -130));
        var need = FromMidJanuary(today);
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, history));
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(3_000)), new PeriodPart(Jan, Cents(1_120)) }, Fund(need, history, today, Scale.Fortnight));
    }

    [Fact]
    public void A_fortnight_over_the_month_end_reads_Januarys_need_by_a_date_after_Decembers_add()
    {
        // As above with a 20.00 refund on the line in December: before the press December ends at -10.00 and carries
        // nothing; after its 30.00 add it ends at 20.00, which carries into January's cycle, so January needs 8.00 and the
        // fortnight takes two shares of 1.60. Read from the history before December's add, January would take 11.20.
        var today = D(2026, 12, 28);
        var history = History(Budget().Allocate(Nov, Line, 100).Allocate(Dec, Line, -130).Refund(Scenario.Cash, D(2026, 12, 10), 20, Line));
        Assert.Equal(new[] { new PeriodPart(Dec, Cents(3_000)), new PeriodPart(Jan, Cents(320)) }, Fund(FromMidJanuary(today), history, today, Scale.Fortnight));
    }

    // ---- A need of nothing with money carried in ----

    [Theory]
    [InlineData(-130, 3_000)]
    [InlineData(-60, 0)]
    [InlineData(-100, 0)]
    public void A_need_of_nothing_with_money_carried_in_puts_back_only_what_was_taken_out_beyond_the_carry_to_Plan_as_to_Needed(long december, long add)
    {
        // 0.00 a month, top up, 100.00 carried into December: all of it is surplus, so both targets are -100.00 as a whole.
        var today = D(2026, 12, 9);
        var need = new MonthlyNeed(Money.Zero);
        var history = History(Budget().Allocate(Nov, Line, 100).Allocate(Dec, Line, december));
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month })
        {
            Assert.Equal(add, Total(Plan(need, history, today, scale)));
            Assert.Equal(add, Total(Fund(need, history, today, scale)));
        }
    }

    /// <summary>
    /// 25.00 a week, top up, funded to Plan at the start of every month and 25.00 spent every Friday: each month's
    /// Available at its end, from the first month on.
    /// </summary>
    private static long[] FundedToPlanForAYear(YearMonth start)
    {
        var need = new WeeklyNeed(Cents(2_500));
        var s = new Scenario().StartingBalance(Scenario.Cash, start.First, 100_000);
        var month = start;
        for (var i = 0; i < 12; i++, month = month.Next)
        {
            var history = NeedHistory.From(s.Run(start, month), Line, start);
            foreach (var part in PeriodFunding.PlanThrough(need, history, month, month.Last, Friday).Where(p => !p.Add.IsZero))
                Alloc(s, part.Month, part.Add.Cents);
            for (var day = month.First; day <= month.Last; day = day.AddDays(1))
                if (day.DayOfWeek == Friday) s.Spend(Scenario.Cash, day, 25, Line);
        }
        var result = s.Run(start, month.Previous);
        return Enumerable.Range(0, 12).Select(i => result.Month(start.AddMonths(i)).Category(Line).Available.Cents).ToArray();
    }

    [Fact]
    public void Funded_to_Plan_every_month_a_weekly_need_is_never_short_once_the_short_months_come_first()
    {
        // Begun November 2026 (two four-Friday months before January's five). Fund to Plan funds 108.34 (owner, 3 December
        // 2026), and 108.34 x 3 is 325.02, so each five-Friday month ends 0.02 more over than the last, where 108.33 left it a
        // cent short. The year ends a few cents over, by design.
        Assert.Equal(new long[] { 834, 1_668, 2, 836, 1_670, 4, 838, 1_672, 6, 840, 1_674, 8 }, FundedToPlanForAYear(Scenario.Nov));
    }

    [Fact]
    public void A_budget_begun_on_a_five_Friday_month_is_short_in_that_month_once_and_then_as_any_other()
    {
        // Begun January 2027: 108.34 against 125.00, 16.66 short in January only; overspending never carries.
        var available = FundedToPlanForAYear(Jan);
        Assert.Equal(-1_666, available[0]);
        Assert.Equal(new long[] { 834, 1_668, 2, 836, 1_670, 4, 838, 1_672, 6, 840 }, available[1..11]);
        // December 2027 follows only one four-Friday month (2027 holds 53 Fridays), so it ends 8.26 short.
        Assert.Equal(-826, available[11]);
    }

    [Theory]
    [MemberData(nameof(KindsAndBudgets))]
    public void After_Plans_parts_are_allocated_Fund_to_Plan_reads_zero_and_never_takes_away(int kind, int budget)
    {
        foreach (var today in new[] { D(2026, 12, 9), D(2026, 12, 28), D(2026, 12, 30) })
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month })
        {
            var s = BudgetNumbered(budget);
            var need = Kind(kind, today);
            var parts = Plan(need, History(s), today, scale);
            Assert.All(parts, p => Assert.False(p.Add.IsNegative));
            foreach (var part in parts.Where(p => !p.Add.IsZero)) Alloc(s, part.Month, part.Add.Cents);
            Assert.Equal(0, Total(Plan(need, History(s), today, scale)));
        }
    }

    // ---- i and edges ----

    [Fact]
    public void A_need_by_a_date_counts_nothing_before_its_start_date()
    {
        var today = D(2026, 12, 14);
        var need = new BillNeed(Cents(2_800), new Schedule(new MonthlyOnDay(15)), D(2027, 1, 15), today);
        Assert.Equal(Money.Zero, need.DueOnDatesIn(new DatePeriod(D(2026, 12, 1), D(2026, 12, 31))));
        Assert.Equal(Cents(2_800), need.DueOnDatesIn(new DatePeriod(D(2027, 1, 1), D(2027, 1, 31))));
        Assert.Equal(Cents(2_800), Netflix(D(2026, 12, 20)).DueOnDatesIn(new DatePeriod(D(2026, 12, 1), D(2026, 12, 20))));
    }

    [Fact]
    public void A_funding_date_before_the_first_month_is_refused()
    {
        Assert.Throws<ArgumentException>(() => PeriodFunding.Through(new WeeklyNeed(Cents(100)), History(Budget()), Dec, D(2026, 11, 30), Friday));
    }

    // ---- The history after an add ----

    [Theory]
    [InlineData(100, 30, 50)]
    [InlineData(100, 200, 50)]
    [InlineData(100, 200, 150)]
    [InlineData(0, 0, 70)]
    public void A_history_with_an_allocation_added_reads_as_the_budget_run_with_it(long allocated, long spent, long added)
    {
        Scenario Make(long nov)
        {
            var s = Budget().Spend(Scenario.Cash, D(2026, 11, 20), spent, Line);
            if (nov != 0) s.Allocate(Nov, Line, nov);
            return s;
        }

        var added_ = History(Make(allocated)).WithAllocationAdded(Nov, Money.FromCents(added * 100));
        var rerun = History(Make(allocated + added));
        foreach (var month in new[] { Nov, Dec, Jan })
        {
            Assert.Equal(rerun.CarryInto(month), added_.CarryInto(month));
            Assert.Equal(rerun.AllocatedIn(month), added_.AllocatedIn(month));
        }
    }

    [Fact]
    public void A_history_made_without_Available_figures_cannot_take_an_added_allocation()
    {
        var history = new NeedHistory(Dec, Dec, new[] { Money.Zero }, new[] { Money.Zero });
        Assert.Throws<InvalidOperationException>(() => history.WithAllocationAdded(Dec, Cents(100)));
    }

    // ---- A snoozed month (SPEC 4.47) ----

    [Fact]
    public void A_snoozed_month_is_given_nothing_and_the_next_reads_the_history_without_it()
    {
        // 90.00 by 15 February, saved over three months from December: 30.00 a month.
        var bill = new BillNeed(Cents(9_000), new Schedule(new MonthlyOnDay(15, 3, Nov)), D(2026, 11, 15), D(2026, 12, 10));
        var history = History(Budget());
        Assert.Equal([(Dec, Cents(3_000)), (Jan, Cents(3_000))],
            PeriodFunding.Through(bill, history, Dec, D(2027, 1, 31), Friday).Select(p => (p.Month, p.Add)));
        // With December snoozed January asks for half of what is left, not for the share it had when December was funded.
        Assert.Equal([(Dec, Money.Zero), (Jan, Cents(4_500))],
            PeriodFunding.Through(bill, history, Dec, D(2027, 1, 31), Friday, month => month == Dec).Select(p => (p.Month, p.Add)));
    }
}
