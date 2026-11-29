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
            new Schedule(new MonthlyOnDay(15, 6, new YearMonth(2027, 2))), null);
        Assert.Equal(Dollars(190), rates.PlanFigure(Scale.Month));
        Assert.Equal(Money.FromCents(4385), rates.PlanFigure(Scale.Week));
        Assert.Equal(Dollars(2280), rates.PlanFigure(Scale.Year));

        // Every three weeks: 52/3 a year.
        var threeWeekly = new BillNeed(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 1, 1), 3)), null);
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
        Assert.Equal(Dollars(400), need.NowFigure(Scale.Week, D(2026, 12, 2), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Dollars(800), need.NowFigure(Scale.Fortnight, D(2026, 12, 2), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Dollars(2000), need.NowFigure(Scale.Month, D(2027, 1, 20), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Dollars(400 * 52), need.NowFigure(Scale.Year, D(2026, 6, 1), Friday, Money.Zero, Money.Zero));
    }

    [Fact]
    public void Now_figure_for_a_monthly_need_counts_firsts_of_the_month_in_the_period()
    {
        var need = new MonthlyNeed(Dollars(500));
        // Week of 30 November 2026 contains 1 December.
        Assert.Equal(Dollars(500), need.NowFigure(Scale.Week, D(2026, 12, 2), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Money.Zero, need.NowFigure(Scale.Week, D(2026, 12, 9), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Dollars(6000), need.NowFigure(Scale.Year, D(2026, 12, 9), Friday, Money.Zero, Money.Zero));
    }

    [Fact]
    public void Now_figure_for_a_bill_counts_occurrences_in_the_period()
    {
        var fortnightly = new BillNeed(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 10, 1), 2)), null);
        // Week of Monday 28 September to Sunday 4 October holds 1 October.
        Assert.Equal(Dollars(100), fortnightly.NowFigure(Scale.Week, D(2026, 10, 1), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Dollars(100), fortnightly.NowFigure(Scale.Fortnight, D(2026, 10, 7), Friday, Money.Zero, Money.Zero));
        Assert.Equal(Dollars(2600), fortnightly.NowFigure(Scale.Year, D(2027, 3, 1), Friday, Money.Zero, Money.Zero));
    }

    [Fact]
    public void Now_figure_for_a_bill_does_not_count_an_occurrence_already_paid()
    {
        var bill = new BillNeed(Dollars(100), new Schedule(new EveryNWeeks(D(2026, 10, 1), 2)), D(2026, 10, 1));
        Assert.Equal(Money.Zero, bill.NowFigure(Scale.Week, D(2026, 10, 1), Friday, Money.Zero, Money.Zero));
    }

    [Fact]
    public void Now_figure_at_month_scale_is_the_needed_for_month_figure()
    {
        var rates = new BillNeed(Dollars(1140),
            new Schedule(new MonthlyOnDay(15, 6, new YearMonth(2027, 2))), D(2026, 8, 15));
        Assert.Equal(Dollars(190), rates.NowFigure(Scale.Month, D(2026, 12, 10), Friday, Dollars(570), Money.Zero));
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
