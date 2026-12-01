using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Needs;

public class ScaleTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private const DayOfWeek Friday = DayOfWeek.Friday;

    // ---- Periods ----

    [Fact]
    public void Week_is_Monday_to_Sunday_containing_the_reference_date()
    {
        Assert.Equal(new DatePeriod(D(2026, 11, 30), D(2026, 12, 6)), ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 2)));
        Assert.Equal(new DatePeriod(D(2026, 11, 30), D(2026, 12, 6)), ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 6)));
    }

    [Fact]
    public void Fortnight_is_the_reference_week_plus_the_next()
    {
        Assert.Equal(new DatePeriod(D(2026, 11, 30), D(2026, 12, 13)), ScaleMaths.PeriodFor(Scale.Fortnight, D(2026, 12, 2)));
    }

    [Fact]
    public void Month_and_year_are_calendar_periods()
    {
        Assert.Equal(new DatePeriod(D(2028, 2, 1), D(2028, 2, 29)), ScaleMaths.PeriodFor(Scale.Month, D(2028, 2, 10)));
        Assert.Equal(new DatePeriod(D(2026, 1, 1), D(2026, 12, 31)), ScaleMaths.PeriodFor(Scale.Year, D(2026, 12, 2)));
    }

    [Fact]
    public void A_period_cannot_end_before_it_starts()
    {
        Assert.ThrowsAny<ArgumentException>(() => new DatePeriod(D(2026, 12, 2), D(2026, 12, 1)));
    }

    // ---- Plan (averaged) ----

    [Fact]
    public void Plan_figure_for_a_weekly_need_annualises_by_52()
    {
        var need = new WeeklyNeed(Dollars(400));
        Assert.Equal(Dollars(400), need.PlanFigure(Scale.Week));
        Assert.Equal(Dollars(800), need.PlanFigure(Scale.Fortnight));
        Assert.Equal(Money.FromCents(173333), need.PlanFigure(Scale.Month));
        Assert.Equal(Dollars(20800), need.PlanFigure(Scale.Year));
    }

    [Fact]
    public void Plan_figure_for_a_monthly_need_annualises_by_12()
    {
        var need = new MonthlyNeed(Dollars(1000));
        Assert.Equal(Money.FromCents(23077), need.PlanFigure(Scale.Week));
        Assert.Equal(Money.FromCents(46154), need.PlanFigure(Scale.Fortnight));
        Assert.Equal(Dollars(1000), need.PlanFigure(Scale.Month));
        Assert.Equal(Dollars(12000), need.PlanFigure(Scale.Year));
    }

    [Fact]
    public void Plan_figure_for_a_pay_uses_the_same_sum()
    {
        var fortnightly = new Pay(Dollars(2000), new Schedule(new EveryNWeeks(D(2026, 10, 1), 2)));
        Assert.Equal(Money.FromCents(433333), fortnightly.PlanFigure(Scale.Month));
        Assert.Equal(Dollars(1000), fortnightly.PlanFigure(Scale.Week));
        Assert.Equal(Dollars(52000), fortnightly.PlanFigure(Scale.Year));

        var monthlyPay = new Pay(Dollars(6000), new Schedule(new MonthlyNthWeekday(WeekOfMonth.Last, Friday), 5));
        Assert.Equal(Money.FromCents(276923), monthlyPay.PlanFigure(Scale.Fortnight));
    }

    // ---- What falls due (SPEC 2.3) ----

    [Fact]
    public void What_falls_due_for_a_weekly_need_counts_the_nominated_weekday_in_the_period()
    {
        var need = new WeeklyNeed(Dollars(400));
        Assert.Equal(Dollars(400), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 2)), Friday));
        Assert.Equal(Dollars(800), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Fortnight, D(2026, 12, 2)), Friday));
        Assert.Equal(Dollars(400 * 52), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Year, D(2026, 6, 1)), Friday));
    }

    [Fact]
    public void What_falls_due_for_a_monthly_need_is_its_weekly_shares()
    {
        var need = new MonthlyNeed(Dollars(400));
        Assert.Equal(Dollars(100), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 2)), Friday));
        Assert.Equal(Dollars(80), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Week, D(2027, 1, 13)), Friday));
        Assert.Equal(Dollars(4800), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Year, D(2026, 12, 9)), Friday));
    }

    [Fact]
    public void Shares_split_a_month_equally_with_odd_cents_to_the_earliest_and_add_up_exactly()
    {
        var january = new YearMonth(2027, 1);
        var fridays = new[] { D(2027, 1, 1), D(2027, 1, 8), D(2027, 1, 15), D(2027, 1, 22), D(2027, 1, 29) };
        Assert.All(fridays, f => Assert.Equal(Dollars(20), ScaleMaths.MonthShareInPeriod(Dollars(100), january, new DatePeriod(f, f), Friday)));

        var odd = fridays.Select(f => ScaleMaths.MonthShareInPeriod(Money.FromCents(10001), january, new DatePeriod(f, f), Friday)).ToList();
        Assert.Equal(new[] { 2001L, 2000, 2000, 2000, 2000 }, odd.Select(m => m.Cents));
        Assert.Equal(Money.FromCents(10001), ScaleMaths.MonthShareInPeriod(Money.FromCents(10001), january, new DatePeriod(january.First, january.Last), Friday));
        // Nominated weekdays outside the month take nothing from it.
        Assert.Equal(Money.Zero, ScaleMaths.MonthShareInPeriod(Dollars(100), january, new DatePeriod(D(2026, 12, 21), D(2026, 12, 31)), Friday));
    }

    [Fact]
    public void A_period_that_straddles_two_months_takes_each_months_share_for_the_weekday_it_contains()
    {
        // Fortnight from Monday 21 December 2026: Friday 25 December (a quarter of December's 400.00) and
        // Friday 1 January 2027 (a fifth of January's 400.00).
        var need = new MonthlyNeed(Dollars(400));
        Assert.Equal(Dollars(180), need.DueInPeriod(new DatePeriod(D(2026, 12, 21), D(2027, 1, 3)), Friday));
    }

    // ---- Week and Fortnight Now: still to allocate this month, spread over the weeks left (SPEC 2.3) ----

    private static readonly YearMonth Dec2026 = new(2026, 12);
    private static readonly YearMonth Jan2027 = new(2027, 1);

    private static Money Week(Money needed, Money allocated, YearMonth month, DateOnly reference, DateOnly inWeek) =>
        ScaleMaths.StillToAssignInPeriod(needed, allocated, month, reference, ScaleMaths.PeriodFor(Scale.Week, inWeek), Friday);

    [Fact]
    public void Five_week_month_with_nothing_allocated_shows_a_fifth_of_28_each_week()
    {
        // January 2027 has five Fridays; today Friday 1 January, in the month's first week.
        Assert.Equal(Money.FromCents(560), Week(Dollars(28), Money.Zero, Jan2027, D(2027, 1, 1), D(2027, 1, 1)));
        Assert.Equal(Money.FromCents(560), Week(Dollars(28), Money.Zero, Jan2027, D(2027, 1, 1), D(2027, 1, 29)));
    }

    [Fact]
    public void Today_in_the_months_last_week_with_nothing_allocated_shows_all_28_this_week()
    {
        Assert.Equal(Dollars(28), Week(Dollars(28), Money.Zero, Jan2027, D(2027, 1, 27), D(2027, 1, 27)));
    }

    [Fact]
    public void Fourteen_allocated_in_the_first_week_and_viewed_in_the_second_spreads_14_over_three_weeks()
    {
        var reference = D(2026, 12, 9);
        Assert.Equal(Money.FromCents(467), Week(Dollars(28), Dollars(14), Dec2026, reference, D(2026, 12, 9)));
        Assert.Equal(Money.FromCents(467), Week(Dollars(28), Dollars(14), Dec2026, reference, D(2026, 12, 16)));
        Assert.Equal(Money.FromCents(466), Week(Dollars(28), Dollars(14), Dec2026, reference, D(2026, 12, 23)));
        // The fortnight holds the first two shares.
        Assert.Equal(Money.FromCents(934), ScaleMaths.StillToAssignInPeriod(Dollars(28), Dollars(14), Dec2026, reference, ScaleMaths.PeriodFor(Scale.Fortnight, reference), Friday));
    }

    [Fact]
    public void Netflix_28_in_a_four_week_month_shows_7_a_week_and_14_a_fortnight_then_0_once_allocated()
    {
        var reference = D(2026, 12, 2);
        Assert.Equal(Dollars(7), Week(Dollars(28), Money.Zero, Dec2026, reference, reference));
        Assert.Equal(Dollars(14), ScaleMaths.StillToAssignInPeriod(Dollars(28), Money.Zero, Dec2026, reference, ScaleMaths.PeriodFor(Scale.Fortnight, reference), Friday));
        foreach (var week in new[] { D(2026, 12, 2), D(2026, 12, 9), D(2026, 12, 16), D(2026, 12, 23) })
            Assert.Equal(Money.Zero, Week(Dollars(28), Dollars(28), Dec2026, D(2026, 12, 2), week));
    }

    [Fact]
    public void Over_allocated_shows_nothing_in_any_week()
    {
        foreach (var week in new[] { D(2026, 12, 2), D(2026, 12, 9), D(2026, 12, 16), D(2026, 12, 23), D(2026, 12, 30) })
            Assert.Equal(Money.Zero, Week(Dollars(28), Dollars(40), Dec2026, D(2026, 12, 2), week));
    }

    [Fact]
    public void A_week_holding_no_remaining_weekday_of_the_month_shows_the_first_remaining_share()
    {
        // Saturday 1 May 2027: that week's Friday is 30 April; May has four Fridays (7, 14, 21, 28).
        var may = new YearMonth(2027, 5);
        Assert.Equal(Dollars(7), Week(Dollars(28), Money.Zero, may, D(2027, 5, 1), D(2027, 5, 1)));
    }

    [Fact]
    public void After_the_week_of_the_months_last_weekday_all_that_is_left_shows()
    {
        // Monday 28 December 2026: December's last Friday was the 25th.
        Assert.Equal(Dollars(10), Week(Dollars(28), Dollars(18), Dec2026, D(2026, 12, 28), D(2026, 12, 28)));
    }

    [Fact]
    public void A_fortnight_reaching_into_the_next_month_takes_nothing_from_it()
    {
        // The fortnight from Monday 21 December 2026 holds Friday 25 December and Friday 1 January; only December counts.
        var reference = D(2026, 12, 21);
        Assert.Equal(Dollars(28), ScaleMaths.StillToAssignInPeriod(Dollars(28), Money.Zero, Dec2026, reference, ScaleMaths.PeriodFor(Scale.Fortnight, reference), Friday));
    }

    [Fact]
    public void A_weekly_need_of_400_with_nothing_allocated_shows_400_a_week_and_spreads_what_is_left_once_part_is_allocated()
    {
        var need = new WeeklyNeed(Dollars(400));
        var needed = need.NeededForMonth(Dec2026, Friday, new NeedHistory(Dec2026, Dec2026, new[] { Money.Zero }, new[] { Money.Zero }));
        Assert.Equal(Dollars(400), Week(needed, Money.Zero, Dec2026, D(2026, 12, 2), D(2026, 12, 2)));
        Assert.Equal(Dollars(300), Week(needed, Dollars(400), Dec2026, D(2026, 12, 2), D(2026, 12, 2)));
    }

    [Fact]
    public void A_monthly_need_viewed_from_a_future_months_first_day_counts_all_its_weekdays()
    {
        var need = new MonthlyNeed(Dollars(400));
        var needed = need.NeededForMonth(Jan2027, Friday, new NeedHistory(Jan2027, Jan2027, new[] { Money.Zero }, new[] { Money.Zero }));
        Assert.Equal(Dollars(80), Week(needed, Money.Zero, Jan2027, Jan2027.First, D(2027, 1, 15)));
    }

    [Fact]
    public void Now_figure_for_a_pay_counts_occurrences_in_the_period()
    {
        var pay = new Pay(Dollars(6000), new Schedule(new MonthlyNthWeekday(WeekOfMonth.Last, Friday), 5));
        Assert.Equal(Dollars(12000), pay.NowFigure(Scale.Month, D(2026, 12, 15)));
        Assert.Equal(Money.Zero, pay.NowFigure(Scale.Month, D(2027, 1, 15)));
        Assert.Equal(Dollars(6000), pay.NowFigure(Scale.Week, D(2026, 12, 2)));
    }
}
