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
    public void Plan_figure_for_a_bill_uses_its_exact_occurrences_per_year()
    {
        var rates = new BillNeed(Dollars(1140),
            new Schedule(new MonthlyOnDay(15, 6, new YearMonth(2027, 2))), D(2026, 8, 15), []);
        Assert.Equal(Dollars(190), rates.PlanFigure(Scale.Month));
        Assert.Equal(Money.FromCents(4385), rates.PlanFigure(Scale.Week));
        Assert.Equal(Dollars(2280), rates.PlanFigure(Scale.Year));

        // Every three weeks: 52/3 a year.
        var threeWeekly = new BillNeed(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 1, 1), 3)), D(2026, 1, 1), []);
        Assert.Equal(Money.FromCents(14444), threeWeekly.PlanFigure(Scale.Month));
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

    // ---- Now (actual) ----

    [Fact]
    public void Now_figure_for_a_weekly_need_counts_the_nominated_weekday_in_the_period()
    {
        var need = new WeeklyNeed(Dollars(400));
        Assert.Equal(Dollars(400), need.NowFigure(Scale.Week, D(2026, 12, 2), Friday, Money.Zero));
        Assert.Equal(Dollars(800), need.NowFigure(Scale.Fortnight, D(2026, 12, 2), Friday, Money.Zero));
        Assert.Equal(Dollars(2000), need.NowFigure(Scale.Month, D(2027, 1, 20), Friday, Money.Zero));
        Assert.Equal(Dollars(400 * 52), need.NowFigure(Scale.Year, D(2026, 6, 1), Friday, Money.Zero));
    }

    // ---- A month's money spread across its weeks (SPEC 2.3) ----

    [Fact]
    public void Monthly_need_of_400_shows_100_a_week_and_200_a_fortnight_in_a_four_Friday_month()
    {
        var need = new MonthlyNeed(Dollars(400));
        Assert.Equal(Dollars(100), need.NowFigure(Scale.Week, D(2026, 12, 2), Friday, Money.Zero));
        Assert.Equal(Dollars(100), need.NowFigure(Scale.Week, D(2026, 12, 9), Friday, Money.Zero));
        Assert.Equal(Dollars(200), need.NowFigure(Scale.Fortnight, D(2026, 12, 2), Friday, Money.Zero));
        Assert.Equal(Dollars(4800), need.NowFigure(Scale.Year, D(2026, 12, 9), Friday, Money.Zero));
    }

    [Fact]
    public void Monthly_need_of_400_shows_80_a_week_in_a_five_Friday_month()
    {
        var need = new MonthlyNeed(Dollars(400));
        Assert.Equal(Dollars(80), need.NowFigure(Scale.Week, D(2027, 1, 13), Friday, Money.Zero));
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
        Assert.Equal(Dollars(180), need.NowFigure(Scale.Fortnight, D(2026, 12, 21), Friday, Money.Zero));
        Assert.Equal(Dollars(180), need.DueInPeriod(new DatePeriod(D(2026, 12, 21), D(2027, 1, 3)), Friday));
    }

    [Fact]
    public void A_400_monthly_bill_fully_due_this_month_shows_100_a_week_in_a_four_week_month()
    {
        foreach (var bill in BillShapes.PaidThrough(Dollars(400), new Schedule(new MonthlyOnDay(14)), D(2026, 11, 14), start: D(2026, 9, 14)))
        {
            Assert.Equal(Dollars(100), bill.NowFigure(Scale.Week, D(2026, 12, 2), Friday, Money.Zero));
            Assert.Equal(Dollars(100), bill.NowFigure(Scale.Week, D(2026, 12, 16), Friday, Money.Zero));
            Assert.Equal(Dollars(200), bill.NowFigure(Scale.Fortnight, D(2026, 12, 2), Friday, Money.Zero));
            // What falls due is the whole bill in the week of 14 December and nothing in the other weeks.
            Assert.Equal(Money.Zero, bill.DueInPeriod(new DatePeriod(D(2026, 11, 30), D(2026, 12, 6)), Friday));
            Assert.Equal(Dollars(400), bill.DueInPeriod(new DatePeriod(D(2026, 12, 14), D(2026, 12, 20)), Friday));
        }
    }

    [Fact]
    public void A_bills_weekly_share_comes_from_the_viewed_months_needed_figure_and_only_its_own_weekdays()
    {
        // Fortnightly 100.00 from 1 October 2026: three occurrences in October, which has five Fridays.
        foreach (var fortnightly in BillShapes.PaidThrough(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 10, 1), 2)), D(2026, 9, 17), start: D(2026, 9, 3)))
        {
            // Week of Monday 28 September holds Friday 2 October: one fifth of October's 300.00.
            Assert.Equal(Dollars(60), fortnightly.NowFigure(Scale.Week, D(2026, 10, 1), Friday, Money.Zero));
            // The fortnight from Monday 5 October holds two October Fridays, the 9th and the 16th.
            Assert.Equal(Dollars(120), fortnightly.NowFigure(Scale.Fortnight, D(2026, 10, 7), Friday, Money.Zero));
            // The Year figure is what falls due in the year.
            Assert.Equal(Dollars(2600), fortnightly.NowFigure(Scale.Year, D(2027, 3, 1), Friday, Money.Zero));
        }
    }

    [Fact]
    public void What_falls_due_for_a_bill_does_not_count_an_occurrence_already_paid()
    {
        foreach (var bill in BillShapes.PaidThrough(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 10, 1), 2)), D(2026, 10, 1), start: D(2026, 9, 3)))
        {
            Assert.Equal(Money.Zero, bill.DueInPeriod(new DatePeriod(D(2026, 9, 28), D(2026, 10, 4)), Friday));
            Assert.Equal(Dollars(100), bill.DueInPeriod(new DatePeriod(D(2026, 10, 12), D(2026, 10, 18)), Friday));
        }
    }

    [Fact]
    public void Now_figure_at_month_scale_is_the_needed_for_month_figure()
    {
        foreach (var rates in BillShapes.PaidThrough(Dollars(1140),
            new Schedule(new MonthlyOnDay(15, 6, new YearMonth(2027, 2))), D(2026, 8, 15), start: D(2026, 2, 15)))
            Assert.Equal(Dollars(190), rates.NowFigure(Scale.Month, D(2026, 12, 10), Friday, Dollars(570)));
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
