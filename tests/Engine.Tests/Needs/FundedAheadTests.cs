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
    public void A_bill_is_charged_its_full_amount_in_the_week_it_falls_due()
    {
        // 400.00 due 14 December, paid through 14 November: weeks 0 and 1 owe nothing, week 2 owes 400.00.
        foreach (var bill in BillShapes.PaidThrough(Dollars(400), new Schedule(new MonthlyOnDay(14)), D(2026, 11, 14), start: D(2026, 9, 14)))
        {
            var short1 = Run(Money.Zero, new FundedAheadCategory(Dollars(399), bill));
            Assert.Equal(new FundedAheadRun(2, D(2026, 12, 13)), short1.PerCategory[0]);
            var enough = Run(Money.Zero, new FundedAheadCategory(Dollars(400), bill));
            Assert.Equal(new FundedAheadRun(6, D(2027, 1, 10)), enough.PerCategory[0]);
        }
    }

    [Fact]
    public void A_bill_already_paid_this_week_is_not_counted_again()
    {
        foreach (var bill in BillShapes.PaidThrough(Dollars(50), new Schedule(new MonthlyOnDay(2)), D(2026, 12, 2), start: D(2026, 10, 2)))
        {
            var result = Run(Money.Zero, new FundedAheadCategory(Money.Zero, bill));
            Assert.Equal(new FundedAheadRun(4, D(2026, 12, 27)), result.PerCategory[0]);
        }
    }

    [Fact]
    public void An_overdue_bill_is_charged_in_the_first_week_before_any_future_week()
    {
        // 80.00 monthly on the 14th, paid through 14 October, so 14 November is overdue on 2 December.
        // Week 0 (30 Nov to 6 Dec): overdue 80.00, cumulative 80.00, covered.
        // Week 1 (7 to 13 Dec): nothing due, cumulative 80.00, covered.
        // Week 2 (14 to 20 Dec): 14 December due, cumulative 160.00 > 80.00, not covered.
        foreach (var bill in BillShapes.PaidThrough(Dollars(80), new Schedule(new MonthlyOnDay(14)), D(2026, 10, 14), start: D(2026, 8, 14)))
        {
            var result = Run(Money.Zero, new FundedAheadCategory(Dollars(80), bill));
            Assert.Equal(new FundedAheadRun(2, D(2026, 12, 13)), result.PerCategory[0]);
            Assert.Equal(new FundedAheadRun(2, D(2026, 12, 13)), result.Overall);
        }
    }

    [Fact]
    public void An_overdue_bill_the_money_cannot_cover_leaves_no_weeks()
    {
        // Paid through 14 September: October and November are both overdue (160.00) against 100.00 held.
        foreach (var bill in BillShapes.PaidThrough(Dollars(80), new Schedule(new MonthlyOnDay(14)), D(2026, 9, 14), start: D(2026, 7, 14)))
        {
            var result = Run(Dollars(50), new FundedAheadCategory(Dollars(100), bill));
            Assert.Equal(new FundedAheadRun(0, D(2026, 11, 29)), result.PerCategory[0]);
            // Overall adds 50.00 of unallocated cash: 150.00 still does not cover 160.00.
            Assert.Equal(new FundedAheadRun(0, D(2026, 11, 29)), result.Overall);
        }
    }

    [Fact]
    public void A_gap_before_this_week_is_charged_in_week_0_and_a_gap_inside_the_walk_in_its_own_week()
    {
        // 10.00 every Wednesday from 4 November 2026. Settled: 4, 11 and 25 November, 2 and 16 December.
        // 18 November (before this week) and 9 December (inside the walk) are gaps.
        // Week 0 (30 Nov to 6 Dec): the 18 November gap, 10.00; 2 December is paid. Cumulative 10.00.
        // Week 1 (7 to 13 Dec): 9 December, 10.00. Cumulative 20.00.
        // Week 2 (14 to 20 Dec): 16 December is paid. Cumulative 20.00.
        // Week 3 (21 to 27 Dec): 23 December, 10.00. Cumulative 30.00 > 20.00.
        var weekly = new Schedule(new EveryNWeeks(D(2026, 11, 4), 1));
        var bill = new BillNeed(Dollars(10), weekly, D(2026, 11, 4),
            [D(2026, 11, 4), D(2026, 11, 11), D(2026, 11, 25), D(2026, 12, 2), D(2026, 12, 16)]);
        var result = Run(Money.Zero, new FundedAheadCategory(Dollars(20), bill));
        Assert.Equal(new FundedAheadRun(3, D(2026, 12, 20)), result.PerCategory[0]);
        Assert.Equal(new FundedAheadRun(3, D(2026, 12, 20)), result.Overall);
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
