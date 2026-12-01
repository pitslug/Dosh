using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// SPEC 2.2 and the worked examples of 4.15: a need by a date is judged by what was assigned towards it in its cycle,
/// never by spending. Every budget runs through <see cref="Scenario.Run"/>, which checks conservation, and each
/// figure is asserted with the payment absent, early and late where the spec asks for it.
/// </summary>
public class BillNeedTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private static Money Cents(long cents) => Money.FromCents(cents);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Line = Scenario.Fuel;

    private static readonly YearMonth Sep = new(2026, 9);
    private static readonly YearMonth Oct = new(2026, 10);
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;
    private static readonly YearMonth Feb = Scenario.Feb;

    private static Schedule Monthly(int day) => new(new MonthlyOnDay(day));
    private static Schedule Quarterly19th() => new(new MonthlyOnDay(19, 3, Jan));
    private static Schedule Rates() => new(new MonthlyOnDay(15, 6, Feb));

    /// <summary>The line's history from a scenario run; the first data month is the scenario's earliest.</summary>
    private static NeedHistory History(Scenario s, YearMonth to)
    {
        var first = s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Min();
        return NeedHistory.From(s.Run(first, to), Line, first);
    }

    private static Money AvailableAt(Scenario s, YearMonth month)
    {
        var first = s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Min();
        return s.Run(first, month).Month(month).Category(Line).Available;
    }

    private static Scenario Funded(DateOnly from, long dollars = 10_000) => new Scenario().StartingBalance(Scenario.Cash, from, dollars);

    public enum Paid { Never, Early, Late }

    // ---- Worked example 1: Netflix ----

    [Theory]
    [InlineData(Paid.Never)]
    [InlineData(Paid.Early)]
    [InlineData(Paid.Late)]
    public void Netflix_28_by_the_15th_with_28_allocated_needs_28_and_is_never_underfunded_in_December(Paid paid)
    {
        var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 28);
        if (paid == Paid.Early) s.Spend(Scenario.Cash, D(2026, 12, 13), 28, Line);
        if (paid == Paid.Late) s.Spend(Scenario.Cash, D(2026, 12, 17), 28, Line);
        var history = History(s, Dec);
        for (var day = 1; day <= 31; day++)
        {
            var need = new BillNeed(Dollars(28), Monthly(15), D(2026, 11, 15), D(2026, 12, day));
            Assert.Equal(Dollars(28), need.NeededForMonth(Dec, Friday, history));
            Assert.Equal(Money.Zero, need.Underfunded(Dec, Friday, history, Dollars(28)));
        }
    }

    [Fact]
    public void Netflix_paid_on_the_13th_is_still_covered_ahead_on_the_14th_by_what_was_assigned()
    {
        var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 28).Spend(Scenario.Cash, D(2026, 12, 13), 28, Line);
        var need = new BillNeed(Dollars(28), Monthly(15), D(2026, 11, 15), D(2026, 12, 14));
        Assert.Equal(Money.Zero, AvailableAt(s, Dec));
        var covering = need.CoveringMoney(History(s, Dec), AvailableAt(s, Dec));
        Assert.Equal(Dollars(28), covering);
        // The Runway's week holding the 15th (Monday 14 to Sunday 20 December) is funded.
        Assert.True(need.DueInPeriod(new DatePeriod(D(2026, 12, 14), D(2026, 12, 20)), Friday) <= covering);
    }

    [Fact]
    public void Netflix_week_figure_is_7_and_fortnight_14_before_allocating_and_0_after()
    {
        var reference = D(2026, 12, 2);
        var week = ScaleMaths.PeriodFor(Scale.Week, reference);
        var fortnight = ScaleMaths.PeriodFor(Scale.Fortnight, reference);
        Assert.Equal(Dollars(7), ScaleMaths.StillToAssignInPeriod(Dollars(28), Money.Zero, Dec, reference, week, Friday));
        Assert.Equal(Dollars(14), ScaleMaths.StillToAssignInPeriod(Dollars(28), Money.Zero, Dec, reference, fortnight, Friday));
        Assert.Equal(Money.Zero, ScaleMaths.StillToAssignInPeriod(Dollars(28), Dollars(28), Dec, reference, week, Friday));
        Assert.Equal(Money.Zero, ScaleMaths.StillToAssignInPeriod(Dollars(28), Dollars(28), Dec, reference, fortnight, Friday));
    }

    // ---- Worked example 2 and the 2.2 quarterly tests ----

    private static BillNeed QuarterlyNeed(DateOnly today) => new(Dollars(420), Quarterly19th(), D(2026, 10, 19), today);

    [Theory]
    [InlineData(Paid.Never)]
    [InlineData(Paid.Early)]
    [InlineData(Paid.Late)]
    public void Quarterly_420_with_140_in_November_and_December_asks_140_in_January_however_it_is_paid(Paid paid)
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 140).Allocate(Dec, Line, 140);
        if (paid == Paid.Early) s.Spend(Scenario.Cash, D(2026, 12, 28), 420, Line);
        if (paid == Paid.Late) s.Spend(Scenario.Cash, D(2027, 1, 19), 420, Line);
        var history = History(s, Jan);
        foreach (var today in new[] { D(2026, 12, 1), D(2026, 12, 29), D(2027, 1, 19), D(2027, 1, 20) })
            Assert.Equal(Dollars(140), QuarterlyNeed(today).NeededForMonth(Jan, Friday, history));
        if (paid == Paid.Early)
        {
            // 420.00 out of a line holding 280.00 leaves December 140.00 of cash overspending.
            var first = Nov;
            Assert.Equal(Dollars(140), s.Run(first, Jan).Month(Dec).Category(Line).CashOverspent);
        }
    }

    [Fact]
    public void Quarterly_with_280_allocated_in_December_instead_asks_nothing_in_January()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 140).Allocate(Dec, Line, 280);
        Assert.Equal(Money.Zero, QuarterlyNeed(D(2026, 12, 10)).NeededForMonth(Jan, Friday, History(s, Jan)));
    }

    // ---- Worked example 3: untouched money ----

    [Fact]
    public void Untouched_money_carried_in_means_top_up_asks_nothing_and_set_aside_asks_the_full_amount()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 28);
        var history = History(s, Dec);
        Assert.Equal(Money.Zero, new BillNeed(Dollars(28), Monthly(15), D(2026, 11, 15), D(2026, 12, 2)).NeededForMonth(Dec, Friday, history));
        Assert.Equal(Dollars(28), new BillNeed(Dollars(28), Monthly(15), D(2026, 11, 15), D(2026, 12, 2), NeedMode.SetAside).NeededForMonth(Dec, Friday, history));
    }

    // ---- Worked example 4: the known edge ----

    [Fact]
    public void Known_edge_a_monthly_payment_landing_after_its_cycle_leaves_the_next_month_asking_nothing()
    {
        // 80.00 on the 30th, top up; November's 80.00 allocated, its payment lands on 2 December.
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 80).Spend(Scenario.Cash, D(2026, 12, 2), 80, Line);
        var need = new BillNeed(Dollars(80), Monthly(30), D(2026, 11, 30), D(2026, 12, 2));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec, Friday, History(s, Dec)));
        // After December's own payment the line is 80.00 short.
        s.Spend(Scenario.Cash, D(2026, 12, 30), 80, Line);
        Assert.Equal(Dollars(-80), AvailableAt(s, Dec));
    }

    // ---- Worked example 5: the rates ----

    [Fact]
    public void Rates_added_part_way_through_a_cycle_ask_380_in_December_January_and_February()
    {
        var s = Funded(new DateOnly(2026, 9, 1));
        var need = new BillNeed(Dollars(1140), Rates(), D(2027, 2, 15), D(2026, 12, 1));
        var cycle = need.CycleFor(Dec)!;
        Assert.Equal((Sep, Feb, D(2027, 2, 15), 3), (cycle.Start, cycle.End, cycle.Due, cycle.MonthsLeft));

        Assert.Equal(Dollars(380), need.NeededForMonth(Dec, Friday, History(s, Dec)));
        s.Allocate(Dec, Line, 380);
        Assert.Equal(Dollars(380), need.NeededForMonth(Jan, Friday, History(s, Jan)));
        s.Allocate(Jan, Line, 380);
        Assert.Equal(Dollars(380), need.NeededForMonth(Feb, Friday, History(s, Feb)));
    }

    [Fact]
    public void Rates_in_a_budget_begun_in_December_read_nothing_before_it_and_still_ask_380()
    {
        var s = Funded(Scenario.Dec10);
        var need = new BillNeed(Dollars(1140), Rates(), D(2027, 2, 15), D(2026, 12, 10));
        Assert.Equal(Dollars(380), need.NeededForMonth(Dec, Friday, History(s, Dec)));
    }

    [Fact]
    public void A_month_before_the_first_counting_occurrences_cycle_is_in_no_cycle()
    {
        var need = new BillNeed(Dollars(1140), Rates(), D(2027, 2, 15), D(2026, 7, 1));
        Assert.Null(need.CycleFor(new YearMonth(2026, 7)));
        var s = Funded(new DateOnly(2026, 7, 1));
        Assert.Equal(Money.Zero, need.NeededForMonth(new YearMonth(2026, 7), Friday, History(s, new YearMonth(2026, 7))));
    }

    // ---- Worked example 6: fortnightly covering money ----

    [Fact]
    public void Fortnightly_1500_with_3000_allocated_on_the_10th_has_1500_covering_which_covers_18_December_only()
    {
        var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 3000);
        var need = new BillNeed(Dollars(1500), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), D(2026, 12, 10));
        var covering = need.CoveringMoney(History(s, Dec), AvailableAt(s, Dec));
        Assert.Equal(Dollars(1500), covering);
        Assert.Equal(Dollars(1500), need.DueInPeriod(new DatePeriod(D(2026, 12, 14), D(2026, 12, 20)), Friday));
        Assert.Equal(Dollars(3000), need.DueInPeriod(new DatePeriod(D(2026, 12, 14), D(2027, 1, 3)), Friday));
    }

    // ---- Worked example 7: allocating ahead ----

    [Fact]
    public void Allocating_ahead_to_January_leaves_Decembers_Needed_at_140_and_Januarys_Underfunded_at_0()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 140).Allocate(Jan, Line, 280);
        var need = QuarterlyNeed(D(2026, 12, 10));
        var history = History(s, Jan);
        Assert.Equal(Dollars(140), need.NeededForMonth(Dec, Friday, history));
        Assert.Equal(Dollars(280), need.NeededForMonth(Jan, Friday, history));
        Assert.Equal(Money.Zero, need.Underfunded(Jan, Friday, history, Dollars(280)));

        s.Allocate(Dec, Line, 140);
        Assert.Equal(Dollars(140), need.NeededForMonth(Jan, Friday, History(s, Jan)));
    }

    // ---- Worked example 8: the yearly known edge ----

    [Fact]
    public void Known_edge_a_yearly_payment_landing_after_its_cycle_leaves_the_whole_next_cycle_asking_nothing()
    {
        var feb2026 = new YearMonth(2026, 2);
        var s = Funded(feb2026.First, 20_000);
        for (var m = feb2026; m <= Jan; m = m.Next) s.Allocate(m, Line, 100);
        s.Spend(Scenario.Cash, D(2027, 2, 2), 1200, Line);
        var jan2028 = new YearMonth(2028, 1);
        var history = History(s, jan2028);
        var need = new BillNeed(Dollars(1200), new Schedule(new MonthlyOnDay(19, 12, Jan)), D(2026, 1, 19), D(2027, 2, 2));
        for (var m = Feb; m <= jan2028; m = m.Next)
            Assert.Equal(Money.Zero, need.NeededForMonth(m, Friday, history));
        Assert.Equal(Money.Zero, AvailableAt(s, Feb));
    }

    // ---- Worked example 9 lives in ScaleTests (StillToAssignInPeriod) ----

    // ---- SPEC 2.2 required tests ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Six_monthly_1140_with_190_in_each_earlier_month_asks_190_in_the_due_month_whenever_paid(bool paidAMonthEarly)
    {
        var s = Funded(Sep.First);
        for (var m = Sep; m <= Jan; m = m.Next) s.Allocate(m, Line, 190);
        s.Spend(Scenario.Cash, paidAMonthEarly ? D(2027, 1, 15) : D(2027, 2, 15), 1140, Line);
        var need = new BillNeed(Dollars(1140), Rates(), D(2026, 8, 15), D(2027, 1, 20));
        Assert.Equal(Dollars(190), need.NeededForMonth(Feb, Friday, History(s, Feb)));
    }

    [Theory]
    [InlineData(false, NeedMode.TopUp, 19000)]
    [InlineData(false, NeedMode.SetAside, 19000)]
    [InlineData(true, NeedMode.TopUp, 15834)]
    [InlineData(true, NeedMode.SetAside, 19000)]
    public void Six_monthly_1140_in_the_next_cycles_first_month_asks_by_what_was_carried_in(bool paidAMonthEarly, NeedMode mode, long cents)
    {
        var s = Funded(Sep.First);
        for (var m = Sep; m <= Feb; m = m.Next) s.Allocate(m, Line, 190);
        s.Spend(Scenario.Cash, paidAMonthEarly ? D(2027, 1, 15) : D(2027, 2, 15), 1140, Line);
        var march = new YearMonth(2027, 3);
        var need = new BillNeed(Dollars(1140), Rates(), D(2026, 8, 15), D(2027, 3, 1), mode);
        Assert.Equal(Cents(cents), need.NeededForMonth(march, Friday, History(s, march)));
    }

    [Fact]
    public void Netflix_with_28_allocated_is_not_underfunded_on_any_day_paid_on_the_13th_or_the_17th()
    {
        foreach (var payDay in new[] { 13, 17 })
        {
            var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 28).Spend(Scenario.Cash, D(2026, 12, payDay), 28, Line);
            var history = History(s, Dec);
            for (var day = 1; day <= 31; day++)
                Assert.Equal(Money.Zero, new BillNeed(Dollars(28), Monthly(15), D(2026, 11, 15), D(2026, 12, day)).Underfunded(Dec, Friday, history, Dollars(28)));
        }
    }

    [Fact]
    public void Allocating_to_a_month_leaves_its_figure_unchanged_and_raises_assigned_by_the_allocation()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 140);
        var need = QuarterlyNeed(D(2026, 12, 10));
        var before = History(s, Jan);
        s.Allocate(Dec, Line, 100);
        var after = History(s, Jan);
        Assert.Equal(need.NeededForMonth(Dec, Friday, before), need.NeededForMonth(Dec, Friday, after));
        Assert.Equal(need.CycleFor(Dec, before)!.Assigned + Dollars(100), need.CycleFor(Dec, after)!.Assigned);
    }

    [Fact]
    public void Assigned_counts_the_months_own_allocation_and_is_not_capped_at_the_target()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 140).Allocate(Dec, Line, 140).Allocate(Jan, Line, 140);
        var need = QuarterlyNeed(D(2026, 12, 10));
        var cycle = need.CycleFor(Jan, History(s, Jan))!;
        Assert.Equal((Dollars(420), Dollars(280), Dollars(420), 1, 1), (cycle.Target, cycle.Counted, cycle.Assigned, cycle.MonthsLeft, cycle.DueCount));

        s.Allocate(Jan, Line, 500);
        Assert.Equal(Dollars(920), need.CycleFor(Jan, History(s, Jan))!.Assigned);
        // It stops at the month viewed: January's allocation is not in December's.
        Assert.Equal(Dollars(280), need.CycleFor(Dec, History(s, Jan))!.Assigned);
    }

    [Fact]
    public void Set_aside_leaves_the_carry_out_of_counted_and_assigned_and_top_up_puts_it_in()
    {
        var s = Funded(Scenario.Nov1).Allocate(Oct, Line, 50).Allocate(Nov, Line, 140);
        var history = History(s, Jan);
        var topUp = QuarterlyNeed(D(2026, 12, 10)).CycleFor(Dec, history)!;
        var setAside = new BillNeed(Dollars(420), Quarterly19th(), D(2026, 10, 19), D(2026, 12, 10), NeedMode.SetAside).CycleFor(Dec, history)!;
        Assert.Equal(Dollars(50), topUp.CarryIntoStart);
        Assert.Equal((Dollars(190), Dollars(190)), (topUp.Counted, topUp.Assigned));
        Assert.Equal(Dollars(50), setAside.CarryIntoStart);
        Assert.Equal((Dollars(140), Dollars(140)), (setAside.Counted, setAside.Assigned));
    }

    [Fact]
    public void Fortnightly_need_in_a_three_occurrence_month_asks_for_all_three()
    {
        // From Friday 2 October 2026: 2, 16 and 30 October.
        var s = Funded(new DateOnly(2026, 9, 1));
        var need = new BillNeed(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 10, 2), 2)), D(2026, 10, 2), D(2026, 10, 1));
        var cycle = need.CycleFor(Oct)!;
        Assert.Equal((Oct, Oct, D(2026, 10, 2), 3, Dollars(300)), (cycle.Start, cycle.End, cycle.Due, cycle.DueCount, cycle.Target));
        Assert.Equal(Dollars(300), need.NeededForMonth(Oct, Friday, History(s, Oct)));
    }

    [Fact]
    public void Changing_today_never_changes_the_months_figure()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 100).Spend(Scenario.Cash, D(2026, 12, 3), 60, Line);
        var history = History(s, Feb);
        foreach (var month in new[] { Nov, Dec, Jan, Feb })
        {
            var figures = new[] { D(2026, 1, 1), D(2026, 11, 30), D(2026, 12, 19), D(2027, 1, 20), D(2027, 6, 1) }
                .Select(today => QuarterlyNeed(today).NeededForMonth(month, Friday, history)).Distinct().ToList();
            Assert.Single(figures);
        }
    }

    [Fact]
    public void Covering_money_inside_the_cycle_is_what_was_assigned_and_before_it_begins_is_the_balance_held()
    {
        // Monthly 80.00 on the 15th: 80.00 allocated in December, paid on the 12th.
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 10).Allocate(Dec, Line, 80).Spend(Scenario.Cash, D(2026, 12, 12), 80, Line);
        var history = History(s, Jan);
        var available = AvailableAt(s, Dec);
        Assert.Equal(Dollars(10), available);
        // 10 December: in the cycle of 15 December, so carry into December plus December's allocation.
        Assert.Equal(Dollars(90), new BillNeed(Dollars(80), Monthly(15), D(2026, 11, 15), D(2026, 12, 10)).CoveringMoney(history, available));
        // 15 December: the occurrence is today, not past.
        Assert.Equal(Dollars(90), new BillNeed(Dollars(80), Monthly(15), D(2026, 11, 15), D(2026, 12, 15)).CoveringMoney(history, available));
        // 20 December: the next cycle (January) has not begun, so the balance held now.
        Assert.Equal(Dollars(10), new BillNeed(Dollars(80), Monthly(15), D(2026, 11, 15), D(2026, 12, 20)).CoveringMoney(history, available));
    }

    [Fact]
    public void Covering_money_takes_off_what_fell_due_in_the_cycle_before_today()
    {
        var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 1000);
        var need = new BillNeed(Dollars(1500), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), D(2026, 12, 10));
        Assert.Equal(Money.Zero, need.CoveringMoney(History(s, Dec), AvailableAt(s, Dec)));
    }

    [Fact]
    public void The_strips_extra_counts_allocations_already_made_to_the_coming_cycle_and_nothing_else_does()
    {
        // Monthly 28.00 on the 1st; on 30 December, January's 28.00 is already allocated.
        var s = Funded(Scenario.Nov1).Allocate(Jan, Line, 28);
        var need = new BillNeed(Dollars(28), Monthly(1), D(2026, 12, 1), D(2026, 12, 30));
        var history = History(s, Jan);
        Assert.Equal(Money.Zero, need.CoveringMoney(history, AvailableAt(s, Dec)));
        Assert.Equal(Dollars(28), need.CoveringMoney(history, AvailableAt(s, Dec), stripDate: D(2027, 1, 1)));
    }

    [Fact]
    public void The_strips_extra_inside_a_long_cycle_adds_later_months_of_that_cycle()
    {
        var s = Funded(Scenario.Nov1).Allocate(Nov, Line, 140).Allocate(Jan, Line, 280);
        var need = QuarterlyNeed(D(2026, 12, 10));
        var history = History(s, Jan);
        Assert.Equal(Dollars(140), need.CoveringMoney(history, AvailableAt(s, Dec)));
        Assert.Equal(Dollars(420), need.CoveringMoney(history, AvailableAt(s, Dec), stripDate: D(2027, 1, 19)));
    }

    [Fact]
    public void The_strip_judges_each_date_on_its_own_so_next_months_date_of_a_fortnightly_need_counts_next_months_allocation()
    {
        // 1,500.00 every fortnight from 4 December; 3,000.00 allocated to December and to January; today 12 December.
        var s = Funded(Scenario.Nov1, 20_000).Allocate(Dec, Line, 3000).Allocate(Jan, Line, 3000);
        var need = new BillNeed(Dollars(1500), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), D(2026, 12, 12));
        var history = History(s, Jan);
        var available = AvailableAt(s, Dec);
        // 18 December is in today's month: covering money alone (3,000.00 less the 4 December date).
        Assert.Equal(Dollars(1500), need.CoveringMoney(history, available, stripDate: D(2026, 12, 18)));
        // 1 January adds what is already allocated to January.
        Assert.Equal(Dollars(4500), need.CoveringMoney(history, available, stripDate: D(2027, 1, 1)));
        // Funded ahead and the Runway count only money held now.
        Assert.Equal(Dollars(1500), need.CoveringMoney(history, available));
    }

    [Fact]
    public void Next_due_and_what_falls_due_count_from_today_and_the_start_date()
    {
        var need = new BillNeed(Dollars(28), Monthly(15), D(2027, 2, 15), D(2026, 12, 16));
        Assert.Equal(D(2027, 2, 15), need.NextDue());
        Assert.Equal(Money.Zero, need.DueInPeriod(new DatePeriod(D(2026, 12, 1), D(2027, 1, 31)), Friday));
        var started = new BillNeed(Dollars(28), Monthly(15), D(2026, 11, 15), D(2026, 12, 16));
        Assert.Equal(D(2027, 1, 15), started.NextDue());
        Assert.Equal(Dollars(28), started.DueInPeriod(new DatePeriod(D(2026, 12, 1), D(2027, 1, 31)), Friday));
        Assert.Equal(D(2026, 12, 16), new BillNeed(Dollars(28), Monthly(16), D(2026, 11, 16), D(2026, 12, 16)).NextDue());
    }

    [Fact]
    public void The_start_date_decides_which_dates_count_never_where_the_cycle_begins()
    {
        // Quarterly from 19 January with first date 19 January, added in December: the cycle is November to January.
        var need = new BillNeed(Dollars(420), Quarterly19th(), D(2027, 1, 19), D(2026, 12, 1));
        var cycle = need.CycleFor(Dec)!;
        Assert.Equal((Nov, Jan, 2), (cycle.Start, cycle.End, cycle.MonthsLeft));
        var s = Funded(Scenario.Dec10);
        Assert.Equal(Dollars(210), need.NeededForMonth(Dec, Friday, History(s, Dec)));
    }

    [Fact]
    public void Weekly_dates_put_every_month_in_its_own_cycle()
    {
        var need = new BillNeed(Dollars(50), new Schedule(new EveryNWeeks(D(2026, 12, 4), 1)), D(2026, 12, 4), D(2026, 12, 1));
        var cycle = need.CycleFor(Jan)!;
        Assert.Equal((Jan, Jan, D(2027, 1, 1), 5, Dollars(250)), (cycle.Start, cycle.End, cycle.Due, cycle.DueCount, cycle.Target));
    }

    [Fact]
    public void Past_counts_the_cycles_dates_before_today()
    {
        var need = new BillNeed(Dollars(1500), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), D(2026, 12, 10));
        Assert.Equal(1, need.CycleFor(Dec)!.Past);
        Assert.Equal(2, new BillNeed(Dollars(1500), new Schedule(new EveryNWeeks(D(2026, 12, 4), 2)), D(2026, 12, 4), D(2026, 12, 19)).CycleFor(Dec)!.Past);
    }

    [Fact]
    public void A_need_with_no_date_left_asks_nothing_and_has_no_next_due()
    {
        var need = new BillNeed(Dollars(80), Monthly(14), D(9999, 12, 15), D(9999, 12, 1));
        var dec9999 = new YearMonth(9999, 12);
        Assert.Null(need.CycleFor(dec9999));
        Assert.Null(need.NextDue());
        Assert.Equal(Money.Zero, need.NeededForMonth(dec9999, Friday, new NeedHistory(null, dec9999, new[] { Money.Zero }, new[] { Money.Zero })));
    }

    [Fact]
    public void A_stored_gap_far_above_the_bound_still_gives_every_figure()
    {
        var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 50);
        var history = History(s, Jan);
        foreach (var schedule in new[] { new Schedule(new MonthlyOnDay(15, 100_000, Dec)), new Schedule(new EveryNWeeks(D(2026, 12, 4), 100_000)) })
        {
            var need = new BillNeed(Dollars(80), schedule, D(2026, 12, 1), D(2026, 12, 10));
            Assert.Equal(Dollars(80), need.NeededForMonth(Dec, Friday, history));
            _ = need.NeededForMonth(Jan, Friday, history);
            _ = need.CycleFor(Jan, history);
            _ = need.NextDue();
            _ = need.CoveringMoney(history, AvailableAt(s, Dec));
            _ = need.DueInPeriod(new DatePeriod(D(2026, 12, 1), D(2028, 12, 31)), Friday);
            _ = need.PlanFigure(Scale.Week);
        }
    }

    [Fact]
    public void Negative_amounts_missing_schedules_and_unknown_modes_are_refused()
    {
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Money.FromCents(-1), Monthly(1), D(2026, 1, 1), D(2026, 1, 1)));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), null!, D(2026, 1, 1), D(2026, 1, 1)));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), Monthly(1), D(2026, 1, 1), D(2026, 1, 1), (NeedMode)7));
    }

    [Fact]
    public void Plan_figure_for_a_need_by_a_date_uses_its_exact_dates_per_year()
    {
        var rates = new BillNeed(Dollars(1140), Rates(), D(2027, 2, 15), D(2026, 12, 1));
        Assert.Equal(Dollars(190), rates.PlanFigure(Scale.Month));
        Assert.Equal(Money.FromCents(4385), rates.PlanFigure(Scale.Week));
        Assert.Equal(Dollars(2280), rates.PlanFigure(Scale.Year));
        var threeWeekly = new BillNeed(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 1, 1), 3)), D(2026, 1, 1), D(2026, 12, 1));
        Assert.Equal(Money.FromCents(14444), threeWeekly.PlanFigure(Scale.Month));
    }
}
