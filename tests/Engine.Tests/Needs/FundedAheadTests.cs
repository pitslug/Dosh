using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Needs;

public class FundedAheadTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    // Wednesday 2 December 2026; its week starts Monday 30 November.
    private static readonly DateOnly Today = D(2026, 12, 2);

    private static FundedAheadResult Run(Money unallocatedPlusFutureDraw, params FundedAheadCategory[] categories) =>
        FundedAhead.Calculate(Today, Friday, categories, unallocatedPlusFutureDraw);

    [Fact]
    public void Category_counts_whole_weeks_its_balance_covers_from_this_Monday()
    {
        var result = Run(Money.Zero, new FundedAheadCategory(Dollars(350), new WeeklyNeed(Dollars(100))));
        Assert.Equal(new FundedAheadRun(3, D(2026, 12, 20)), result.PerCategory[0]);
    }

    [Fact]
    public void Category_with_no_need_reports_none()
    {
        var result = Run(Money.Zero, new FundedAheadCategory(Dollars(350), null));
        Assert.Null(result.PerCategory[0]);
    }

    [Fact]
    public void Category_with_a_negative_balance_covers_no_weeks()
    {
        var result = Run(Money.Zero, new FundedAheadCategory(Dollars(-50), new WeeklyNeed(Dollars(100))));
        Assert.Equal(new FundedAheadRun(0, D(2026, 11, 29)), result.PerCategory[0]);
    }

    [Fact]
    public void Monthly_need_falls_due_in_weekly_shares_so_mid_month_leftover_is_not_free()
    {
        // 500.00 a month: December has four Fridays (125.00 each), January five (100.00 each).
        // 300.00 covers the weeks of 4 and 11 December, not the week of 18 December.
        var partial = Run(Money.Zero, new FundedAheadCategory(Dollars(300), new MonthlyNeed(Dollars(500))));
        Assert.Equal(new FundedAheadRun(2, D(2026, 12, 13)), partial.PerCategory[0]);
        // 500.00 covers all of December's four weeks but not the week of Friday 1 January.
        var full = Run(Money.Zero, new FundedAheadCategory(Dollars(500), new MonthlyNeed(Dollars(500))));
        Assert.Equal(new FundedAheadRun(4, D(2026, 12, 27)), full.PerCategory[0]);
    }

    [Fact]
    public void A_need_by_a_date_is_charged_its_full_amount_in_the_week_it_falls_due()
    {
        // 400.00 due 14 December: weeks 0 and 1 owe nothing, week 2 owes 400.00, January's falls in week 6.
        var need = new BillNeed(Dollars(400), new Schedule(new MonthlyOnDay(14)), D(2026, 11, 14), Today);
        var short1 = Run(Money.Zero, new FundedAheadCategory(Dollars(399), need));
        Assert.Equal(new FundedAheadRun(2, D(2026, 12, 13)), short1.PerCategory[0]);
        var enough = Run(Money.Zero, new FundedAheadCategory(Dollars(400), need));
        Assert.Equal(new FundedAheadRun(6, D(2027, 1, 10)), enough.PerCategory[0]);
    }

    [Fact]
    public void A_date_earlier_in_this_week_than_today_is_not_charged_and_nothing_is_ever_overdue()
    {
        // Due on the 1st; today is Wednesday 2 December, so 1 December (and November, unpaid or not) counts for nothing.
        var need = new BillNeed(Dollars(50), new Schedule(new MonthlyOnDay(1)), D(2026, 10, 1), Today);
        var result = Run(Money.Zero, new FundedAheadCategory(Money.Zero, need));
        Assert.Equal(new FundedAheadRun(4, D(2026, 12, 27)), result.PerCategory[0]);
        Assert.Equal(new FundedAheadRun(4, D(2026, 12, 27)), result.Overall);
    }

    [Fact]
    public void Covering_money_is_what_the_walk_spends_for_a_category_and_in_the_pool()
    {
        // The caller passes covering money (SPEC 2.2); a need by a date paid early keeps what was assigned.
        var need = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(14)), D(2026, 11, 14), Today);
        var result = Run(Dollars(80), new FundedAheadCategory(Dollars(80), need));
        Assert.Equal(new FundedAheadRun(6, D(2027, 1, 10)), result.PerCategory[0]);
        // Pool 160.00 covers 14 December and 14 January, not 14 February (week 10).
        Assert.Equal(new FundedAheadRun(10, D(2027, 2, 7)), result.Overall);
    }

    [Fact]
    public void The_walk_stops_at_104_weeks()
    {
        var result = Run(Dollars(1_000_000), new FundedAheadCategory(Dollars(1_000_000), new WeeklyNeed(Dollars(1))));
        var capped = new FundedAheadRun(104, D(2026, 11, 30).AddDays(104 * 7 - 1));
        Assert.Equal(capped, result.PerCategory[0]);
        Assert.Equal(capped, result.Overall);
        Assert.Equal(104, FundedAhead.MaxWeeks);
    }

    [Fact]
    public void Overall_pools_positive_balances_of_categories_with_a_need_plus_unallocated_cash()
    {
        var result = Run(Dollars(250),
            new FundedAheadCategory(Dollars(400), new WeeklyNeed(Dollars(100))),
            new FundedAheadCategory(Dollars(-80), new WeeklyNeed(Dollars(50))),
            new FundedAheadCategory(Dollars(9999), null));
        // Pool = 400 + 0 + 250 = 650; the weekly need is 150, so four weeks (600) are covered.
        Assert.Equal(new FundedAheadRun(4, D(2026, 12, 27)), result.Overall);
        Assert.Equal(new FundedAheadRun(4, D(2026, 12, 27)), result.PerCategory[0]);
        Assert.Equal(new FundedAheadRun(0, D(2026, 11, 29)), result.PerCategory[1]);
        Assert.Null(result.PerCategory[2]);
    }

    [Fact]
    public void Overall_ignores_negative_unallocated_cash()
    {
        var result = Run(Dollars(-1000), new FundedAheadCategory(Dollars(300), new WeeklyNeed(Dollars(100))));
        Assert.Equal(new FundedAheadRun(3, D(2026, 12, 20)), result.Overall);
    }

    [Fact]
    public void Overall_with_no_needs_at_all_is_capped()
    {
        var result = Run(Money.Zero);
        Assert.Equal(104, result.Overall.Weeks);
        Assert.Empty(result.PerCategory);
    }
}
