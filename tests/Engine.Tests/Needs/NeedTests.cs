using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Needs;

public class NeedTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private static readonly YearMonth Dec2026 = new(2026, 12);
    private static readonly YearMonth Jan2027 = new(2027, 1);
    private const DayOfWeek Friday = DayOfWeek.Friday;

    // ---- Weekday counting ----

    [Fact]
    public void December_2026_has_four_Fridays_and_January_2027_has_five()
    {
        Assert.Equal(4, Weekdays.CountInMonth(Dec2026, Friday));
        Assert.Equal(5, Weekdays.CountInMonth(Jan2027, Friday));
    }

    [Fact]
    public void Weekday_count_in_a_range_includes_both_ends()
    {
        Assert.Equal(2, Weekdays.CountInRange(D(2026, 12, 4), D(2026, 12, 11), Friday));
        Assert.Equal(1, Weekdays.CountInRange(D(2026, 12, 4), D(2026, 12, 4), Friday));
        Assert.Equal(0, Weekdays.CountInRange(D(2026, 12, 5), D(2026, 12, 10), Friday));
        Assert.Equal(52, Weekdays.CountInRange(D(2026, 1, 1), D(2026, 12, 31), Friday));
        Assert.Equal(53, Weekdays.CountInRange(D(2026, 1, 1), D(2026, 12, 31), DayOfWeek.Thursday));
    }

    [Fact]
    public void Monday_of_a_date_is_the_start_of_its_Monday_to_Sunday_week()
    {
        Assert.Equal(D(2026, 11, 30), Weekdays.MondayOf(D(2026, 12, 2)));
        Assert.Equal(D(2026, 11, 30), Weekdays.MondayOf(D(2026, 11, 30)));
        Assert.Equal(D(2026, 11, 30), Weekdays.MondayOf(D(2026, 12, 6)));
    }

    // ---- Weekly and monthly needs ----

    [Fact]
    public void Weekly_need_of_400_needs_1600_in_December_2026_and_2000_in_January_2027()
    {
        var need = new WeeklyNeed(Dollars(400));
        Assert.Equal(Dollars(1600), need.NeededForMonth(Dec2026, Friday, Money.Zero));
        Assert.Equal(Dollars(2000), need.NeededForMonth(Jan2027, Friday, Money.Zero));
    }

    [Fact]
    public void Set_aside_weekly_and_monthly_needs_ignore_carry_over()
    {
        Assert.Equal(Dollars(1600), new WeeklyNeed(Dollars(400), NeedMode.SetAside).NeededForMonth(Dec2026, Friday, Dollars(900)));
        Assert.Equal(Dollars(1600), new WeeklyNeed(Dollars(400), NeedMode.SetAside).NeededForMonth(Dec2026, Friday, Dollars(100)));
        Assert.Equal(Dollars(250), new MonthlyNeed(Dollars(250), NeedMode.SetAside).NeededForMonth(Dec2026, Friday, Dollars(900)));
    }

    [Fact]
    public void Top_up_is_the_default_mode()
    {
        Assert.Equal(NeedMode.TopUp, new WeeklyNeed(Dollars(400)).Mode);
        Assert.Equal(NeedMode.TopUp, new MonthlyNeed(Dollars(250)).Mode);
    }

    [Fact]
    public void Top_up_weekly_need_counts_the_carry_over_towards_the_month()
    {
        // Owner's numbers: 400.00 a week, Friday, December 2026 has four Fridays.
        var need = new WeeklyNeed(Dollars(400), NeedMode.TopUp);
        Assert.Equal(Dollars(1500), need.NeededForMonth(Dec2026, Friday, Dollars(100)));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec2026, Friday, Dollars(2000)));
        Assert.Equal(Dollars(2000), need.NeededForMonth(Jan2027, Friday, Money.Zero));
    }

    [Fact]
    public void Top_up_floors_a_negative_carry_at_zero()
    {
        var weekly = new WeeklyNeed(Dollars(400), NeedMode.TopUp);
        Assert.Equal(Dollars(1600), weekly.NeededForMonth(Dec2026, Friday, Dollars(-300)));
        var monthly = new MonthlyNeed(Dollars(250), NeedMode.TopUp);
        Assert.Equal(Dollars(150), monthly.NeededForMonth(Dec2026, Friday, Dollars(100)));
        Assert.Equal(Money.Zero, monthly.NeededForMonth(Dec2026, Friday, Dollars(900)));
    }

    [Fact]
    public void Mode_changes_the_month_figure_only_not_plan_or_shorter_period_figures()
    {
        var topUp = new WeeklyNeed(Dollars(400), NeedMode.TopUp);
        var setAside = new WeeklyNeed(Dollars(400), NeedMode.SetAside);
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month, Scale.Year })
            Assert.Equal(setAside.PlanFigure(scale), topUp.PlanFigure(scale));
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Year })
            Assert.Equal(
                setAside.NowFigure(scale, D(2026, 12, 2), Friday, Dollars(100)),
                topUp.NowFigure(scale, D(2026, 12, 2), Friday, Dollars(100)));
        Assert.Equal(Dollars(1500), topUp.NowFigure(Scale.Month, D(2026, 12, 2), Friday, Dollars(100)));
        Assert.Equal(Dollars(1600), setAside.NowFigure(Scale.Month, D(2026, 12, 2), Friday, Dollars(100)));
    }

    [Fact]
    public void Unknown_need_mode_is_rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new WeeklyNeed(Dollars(1), (NeedMode)7));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyNeed(Dollars(1), (NeedMode)7));
    }

    [Fact]
    public void Negative_need_amounts_are_rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new WeeklyNeed(Money.FromCents(-1)));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyNeed(Money.FromCents(-1)));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Money.FromCents(-1), new Schedule(new MonthlyOnDay(1)), D(2026, 1, 1), []));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), null!, D(2026, 1, 1), []));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), new Schedule(new MonthlyOnDay(1)), D(2026, 1, 1), null!));
    }

    // ---- Bills (required tests from spec 2.2) ----
    // Each test that used to take a paid-through date runs through both shapes of settled set that describe it
    // (SPEC 4.15): owed from the day after it with nothing settled, and owed from an earlier start with every
    // occurrence up to it settled. Both give the figure the paid-through form gave.

    private static Schedule Rates() =>
        new(new MonthlyOnDay(15, everyMonths: 6, anchorMonth: new YearMonth(2027, 2)));

    private static Schedule On14th() => new(new MonthlyOnDay(14));

    private static BillNeed[] PaidThrough(Money amount, Schedule schedule, DateOnly paidThrough, DateOnly start) =>
        BillShapes.PaidThrough(amount, schedule, paidThrough, start);

    [Fact]
    public void Six_monthly_bill_of_1140_funded_from_empty_needs_190_every_month_including_the_due_month()
    {
        // Due 15 February 2027. Last paid 15 August 2026. Start setting aside in September.
        foreach (var bill in PaidThrough(Dollars(1140), Rates(), D(2026, 8, 15), start: D(2026, 2, 15)))
        {
            var month = new YearMonth(2026, 9);
            var carry = Money.Zero;
            for (int i = 0; i < 6; i++)
            {
                var needed = bill.NeededForMonth(month, Friday, carry);
                Assert.Equal(Dollars(190), needed);
                carry += needed;
                month = month.Next;
            }
            Assert.Equal(Dollars(1140), carry);
        }
    }

    [Fact]
    public void Bill_paid_on_time_is_not_asked_for_again()
    {
        // December's bill is not yet paid: the whole amount is needed.
        foreach (var bill in PaidThrough(Dollars(80), On14th(), D(2026, 11, 14), start: D(2026, 9, 14)))
            Assert.Equal(Dollars(80), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
        // Paid on 14 December: December is done, January's bill spreads over December and January.
        foreach (var paid in PaidThrough(Dollars(80), On14th(), D(2026, 12, 14), start: D(2026, 9, 14)))
        {
            Assert.Equal(Dollars(40), paid.NeededForMonth(Dec2026, Friday, Money.Zero));
            Assert.Equal(Dollars(80), paid.NeededForMonth(Jan2027, Friday, Money.Zero));
        }

        // The six-monthly rates: 950.00 carried into February plus February's 190.00 paid the 1,140.00 on the
        // 15th, so March starts with nothing carried. The next due is August, six months inclusive.
        foreach (var rates in PaidThrough(Dollars(1140), Rates(), D(2027, 2, 15), start: D(2026, 8, 15)))
            Assert.Equal(Dollars(190), rates.NeededForMonth(new YearMonth(2027, 3), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_paid_a_month_early_is_not_asked_for_in_its_due_month()
    {
        // January's 80.00 was paid in December, so everything through 14 January is settled.
        foreach (var bill in PaidThrough(Dollars(80), On14th(), D(2027, 1, 14), start: D(2026, 10, 14)))
        {
            Assert.Equal(Dollars(40), bill.NeededForMonth(Jan2027, Friday, Money.Zero));
            // Seen from December, the next unpaid is February: three months inclusive, rounded up.
            Assert.Equal(Money.FromCents(2667), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
        }
    }

    // ---- Start-of-month rule (SPEC 2.2) ----
    // A month's figure takes the carry into the month and the occurrences settled when the month began.
    // A payment dated during the month changes neither input, so the figure is the same before and after it.

    [Fact]
    public void Six_monthly_bill_with_950_carried_into_its_due_month_needs_190_that_month_and_190_the_month_after()
    {
        // Due 15 February 2027; last paid 15 August 2026, before February began.
        foreach (var february in PaidThrough(Dollars(1140), Rates(), D(2026, 8, 15), start: D(2026, 2, 15)))
            Assert.Equal(Dollars(190), february.NeededForMonth(new YearMonth(2027, 2), Friday, Dollars(950)));
        // Paid on 15 February with 950.00 + 190.00: March begins with nothing carried and February settled.
        foreach (var march in PaidThrough(Dollars(1140), Rates(), D(2027, 2, 15), start: D(2026, 2, 15)))
            Assert.Equal(Dollars(190), march.NeededForMonth(new YearMonth(2027, 3), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_paid_a_month_late_still_needs_this_months_amount()
    {
        // 80.00 monthly on the 14th; October was allocated 80.00 but not paid, so November begins with 80.00
        // carried and October unsettled. Paying October's bill on 5 November moves neither.
        foreach (var november in PaidThrough(Dollars(80), On14th(), D(2026, 10, 13), start: D(2026, 9, 14)))
        {
            Assert.Equal(Dollars(80), november.NeededForMonth(new YearMonth(2026, 11), Friday, Dollars(80)));
            Assert.Equal(Dollars(80), november.Underfunded(new YearMonth(2026, 11), Friday, Dollars(80), allocatedInMonth: Money.Zero));
        }
    }

    [Fact]
    public void Bill_paid_a_month_early_leaves_that_months_figure_alone_and_the_next_month_spreads_to_the_one_after()
    {
        // 600.00 every six months, due 20 June and 20 December; last paid 20 December 2026.
        var schedule = new Schedule(new MonthlyOnDay(20, everyMonths: 6, anchorMonth: new YearMonth(2027, 6)));
        // May begins with 400.00 carried: 200.00 over May and June. Paying June's bill on 28 May does not move it.
        foreach (var may in PaidThrough(Dollars(600), schedule, D(2026, 12, 20), start: D(2026, 6, 20)))
            Assert.Equal(Dollars(100), may.NeededForMonth(new YearMonth(2027, 5), Friday, Dollars(400)));
        // June begins with June settled (paid 28 May, before June) and 400 + 100 - 600 carried, which floors at
        // zero: the December bill spreads over June to December, seven months, rounded up.
        foreach (var june in PaidThrough(Dollars(600), schedule, D(2027, 6, 20), start: D(2026, 6, 20)))
            Assert.Equal(Money.FromCents(8572), june.NeededForMonth(new YearMonth(2027, 6), Friday, Dollars(-100)));
    }

    [Fact]
    public void Every_unpaid_occurrence_from_the_owed_from_date_is_owed()
    {
        // First due 14 September 2026 and never paid.
        var bill = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), []);
        // September, October, November and December are all owed.
        Assert.Equal(Dollars(320), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
        // Seen from August, before it starts, the first due is September: two months inclusive.
        Assert.Equal(Dollars(40), bill.NeededForMonth(new YearMonth(2026, 8), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_never_paid_and_overdue_asks_for_every_occurrence_from_the_first_of_the_month()
    {
        // Due on the 2nd; nothing owed before December, nothing paid since, and the month is under way.
        foreach (var bill in PaidThrough(Dollars(80), new Schedule(new MonthlyOnDay(2)), D(2026, 11, 30), start: D(2026, 9, 2)))
        {
            Assert.Equal(Dollars(80), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
            Assert.Equal(Dollars(30), bill.NeededForMonth(Dec2026, Friday, Dollars(50)));
            Assert.Equal(Money.Zero, bill.NeededForMonth(Dec2026, Friday, Dollars(500)));
        }
    }

    [Fact]
    public void Bill_last_paid_long_ago_asks_for_every_overdue_occurrence()
    {
        // September, October, November and December are all unpaid.
        foreach (var bill in PaidThrough(Dollars(80), On14th(), D(2026, 8, 14), start: D(2026, 6, 14)))
            Assert.Equal(Dollars(320), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
    }

    [Fact]
    public void Fortnightly_bill_in_a_three_occurrence_month_needs_three_payments()
    {
        var fortnightly = new Schedule(new EveryNWeeks(D(2026, 10, 1), 2));
        foreach (var bill in PaidThrough(Dollars(100), fortnightly, D(2026, 9, 17), start: D(2026, 9, 3)))
            Assert.Equal(Dollars(300), bill.NeededForMonth(new YearMonth(2026, 10), Friday, Money.Zero));
        // Paying the 1st and 15th during October leaves October's inputs, and so its figure, as they were.
        // November begins with everything through 29 October settled: November holds 12 and 26 November.
        foreach (var november in PaidThrough(Dollars(100), fortnightly, D(2026, 10, 29), start: D(2026, 9, 3)))
            Assert.Equal(Dollars(200), november.NeededForMonth(new YearMonth(2026, 11), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_carry_over_never_reduces_the_need_below_zero_and_negative_carry_counts_as_zero()
    {
        foreach (var bill in PaidThrough(Dollars(1140), Rates(), D(2026, 8, 15), start: D(2026, 2, 15)))
        {
            Assert.Equal(Money.Zero, bill.NeededForMonth(new YearMonth(2026, 9), Friday, Dollars(2000)));
            Assert.Equal(Dollars(190), bill.NeededForMonth(new YearMonth(2026, 9), Friday, Dollars(-300)));
        }
    }

    [Fact]
    public void Bill_with_no_occurrence_left_needs_nothing()
    {
        foreach (var bill in PaidThrough(Dollars(80), On14th(), D(9999, 12, 14), start: D(9999, 10, 14)))
        {
            Assert.Equal(Money.Zero, bill.NeededForMonth(new YearMonth(9999, 12), Friday, Money.Zero));
            Assert.Null(bill.NextUnpaid());
        }
    }

    [Fact]
    public void A_bill_starting_three_months_ahead_is_spread_over_the_months_to_its_first_occurrence()
    {
        // 80.00 monthly on the 14th from 14 March 2027, viewed in December 2026: December to March is four months.
        var bill = new BillNeed(Dollars(80), On14th(), D(2027, 3, 14), []);
        Assert.Equal(Dollars(20), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
    }

    // ---- Each occurrence settled on its own (SPEC 4.15) ----

    [Fact]
    public void A_later_occurrence_paid_does_not_pay_an_earlier_unpaid_one()
    {
        // 80.00 monthly on the 14th from 14 October 2026; November paid, October never.
        var bill = new BillNeed(Dollars(80), On14th(), D(2026, 10, 14), [D(2026, 11, 14)]);
        Assert.Equal(D(2026, 10, 14), bill.NextUnpaid());
        // December asks for October's gap and December's own occurrence.
        Assert.Equal(Dollars(160), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
        Assert.Equal(Dollars(80), bill.OverdueBefore(D(2026, 12, 1)));
        // November's occurrence is not charged again in its own week; October's is still owed before it.
        Assert.Equal(Money.Zero, bill.DueInPeriod(new DatePeriod(D(2026, 11, 9), D(2026, 11, 15)), Friday));
        Assert.Equal(Dollars(80), bill.DueInPeriod(new DatePeriod(D(2026, 10, 12), D(2026, 10, 18)), Friday));
    }

    [Fact]
    public void An_unpaid_occurrence_before_a_paid_one_is_asked_for_in_every_later_month_until_it_is_settled()
    {
        // Every occurrence from 14 September 2026 to 14 March 2027 settled except 14 October.
        var paid = On14th().Occurrences(D(2026, 9, 14), D(2027, 3, 14)).Where(d => d != D(2026, 10, 14)).ToList();
        var gap = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), paid);
        foreach (var month in new[] { Dec2026, Jan2027, new YearMonth(2027, 2), new YearMonth(2027, 3) })
            Assert.Equal(Dollars(80), gap.NeededForMonth(month, Friday, Money.Zero));
        // Once October is settled, March spreads April's occurrence over March and April.
        var cured = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), paid.Append(D(2026, 10, 14)));
        Assert.Equal(Dollars(40), cured.NeededForMonth(new YearMonth(2027, 3), Friday, Money.Zero));
    }

    [Fact]
    public void Nothing_before_owed_from_is_owed_and_a_settled_date_before_it_or_off_the_schedule_changes_nothing()
    {
        var plain = new BillNeed(Dollars(80), On14th(), D(2026, 12, 14), []);
        var noise = new BillNeed(Dollars(80), On14th(), D(2026, 12, 14), [D(2026, 11, 14), D(2026, 10, 14), D(2026, 12, 13), D(2026, 12, 13)]);
        foreach (var bill in new[] { plain, noise })
        {
            Assert.Equal(Dollars(80), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
            Assert.Equal(Money.Zero, bill.OverdueBefore(D(2026, 12, 14)));
            Assert.Equal(Dollars(80), bill.OverdueBefore(D(2026, 12, 15)));
            Assert.Equal(D(2026, 12, 14), bill.NextUnpaid());
        }
    }

    [Fact]
    public void A_date_settled_twice_counts_once()
    {
        var bill = new BillNeed(Dollars(80), On14th(), D(2026, 10, 14), [D(2026, 11, 14), D(2026, 11, 14)]);
        Assert.Equal(Dollars(160), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
    }

    [Fact]
    public void A_reversed_window_is_empty_not_a_throw()
    {
        // Owed from 15 January 2027: every window that ends before it holds nothing.
        var bill = new BillNeed(Dollars(80), On14th(), D(2027, 1, 15), []);
        Assert.Equal(Money.Zero, bill.OverdueBefore(D(2026, 12, 1)));
        Assert.Equal(Money.Zero, bill.OverdueBefore(D(2027, 1, 15)));
        Assert.Equal(Money.Zero, bill.OverdueBefore(DateOnly.MinValue));
        Assert.Equal(Money.Zero, bill.DueInPeriod(new DatePeriod(D(2026, 12, 14), D(2026, 12, 20)), Friday));
        // December is before anything is owed: February's occurrence spreads over December to February.
        Assert.Equal(Money.FromCents(2667), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
    }

    [Fact]
    public void Next_unpaid_is_the_first_gap_on_or_after_owed_from()
    {
        var bill = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14),
            [D(2026, 9, 14), D(2026, 10, 14), D(2026, 12, 14), D(2027, 1, 14)]);
        Assert.Equal(D(2026, 11, 14), bill.NextUnpaid());
        var none = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), []);
        Assert.Equal(D(2026, 9, 14), none.NextUnpaid());
    }

    [Fact]
    public void Two_bills_with_the_same_amount_schedule_start_and_settled_dates_are_equal()
    {
        var one = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), [D(2026, 9, 14), D(2026, 10, 14)]);
        var two = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), [D(2026, 10, 14), D(2026, 9, 14), D(2026, 9, 14)]);
        Assert.Equal(one, two);
        Assert.Equal(one.GetHashCode(), two.GetHashCode());
        Assert.NotEqual(one, new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), [D(2026, 9, 14)]));
        Assert.NotEqual(one, new BillNeed(Dollars(80), On14th(), D(2026, 9, 15), [D(2026, 9, 14), D(2026, 10, 14)]));
    }

    [Fact]
    public void Owed_from_and_settled_are_kept_as_given()
    {
        var bill = new BillNeed(Dollars(80), On14th(), D(2026, 9, 14), [D(2026, 9, 14), D(2026, 9, 14)]);
        Assert.Equal(D(2026, 9, 14), bill.OwedFrom);
        Assert.Equal(new[] { D(2026, 9, 14) }, bill.Settled.ToArray());
    }


    // ---- Underfunded ----

    [Fact]
    public void Underfunded_is_need_less_allocation_floored_at_zero()
    {
        Assert.Equal(Dollars(600), Need.Underfunded(Dollars(1600), Dollars(1000)));
        Assert.Equal(Money.Zero, Need.Underfunded(Dollars(1600), Dollars(2000)));
        var weekly = new WeeklyNeed(Dollars(400));
        Assert.Equal(Dollars(1500), weekly.Underfunded(Jan2027, Friday, Money.Zero, Dollars(500)));
        // Top up counts the carry before the allocation; set aside does not.
        Assert.Equal(Dollars(1000), weekly.Underfunded(Dec2026, Friday, Dollars(100), Dollars(500)));
        var setAside = new WeeklyNeed(Dollars(400), NeedMode.SetAside);
        Assert.Equal(Dollars(1100), setAside.Underfunded(Dec2026, Friday, Dollars(100), Dollars(500)));
    }
}
