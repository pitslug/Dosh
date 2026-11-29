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
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Money.FromCents(-1), new Schedule(new MonthlyOnDay(1)), null));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), null!, null));
    }

    // ---- Bills (required tests from spec 2.2) ----

    private static Schedule Rates() =>
        new(new MonthlyOnDay(15, everyMonths: 6, anchorMonth: new YearMonth(2027, 2)));

    [Fact]
    public void Six_monthly_bill_of_1140_funded_from_empty_needs_190_every_month_including_the_due_month()
    {
        // Due 15 February 2027. Last paid 15 August 2026. Start setting aside in September.
        var bill = new BillNeed(Dollars(1140), Rates(), D(2026, 8, 15));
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

    [Fact]
    public void Bill_paid_on_time_is_not_asked_for_again()
    {
        var monthly = new Schedule(new MonthlyOnDay(14));
        // December's bill is not yet paid: the whole amount is needed.
        Assert.Equal(Dollars(80), new BillNeed(Dollars(80), monthly, D(2026, 11, 14)).NeededForMonth(Dec2026, Friday, Money.Zero));
        // Paid on 14 December: December is done, January's bill spreads over December and January.
        var paid = new BillNeed(Dollars(80), monthly, D(2026, 12, 14));
        Assert.Equal(Dollars(40), paid.NeededForMonth(Dec2026, Friday, Money.Zero));
        Assert.Equal(Dollars(80), paid.NeededForMonth(Jan2027, Friday, Money.Zero));

        // The six-monthly rates: 950.00 carried into February plus February's 190.00 paid the 1,140.00 on the
        // 15th, so March starts with nothing carried. The next due is August, six months inclusive.
        var rates = new BillNeed(Dollars(1140), Rates(), D(2027, 2, 15));
        Assert.Equal(Dollars(190), rates.NeededForMonth(new YearMonth(2027, 3), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_paid_a_month_early_is_not_asked_for_in_its_due_month()
    {
        var monthly = new Schedule(new MonthlyOnDay(14));
        // January's 80.00 was paid in December, so paid-through is 14 January.
        var bill = new BillNeed(Dollars(80), monthly, D(2027, 1, 14));
        Assert.Equal(Dollars(40), bill.NeededForMonth(Jan2027, Friday, Money.Zero));
        // Seen from December, the next unpaid is February: three months inclusive, rounded up.
        Assert.Equal(Money.FromCents(2667), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
    }

    // ---- Start-of-month rule (SPEC 2.2) ----
    // A month's figure takes the carry into the month and the paid-through date as it stood when the month began.
    // A payment dated during the month changes neither input, so the figure is the same before and after it.

    [Fact]
    public void Six_monthly_bill_with_950_carried_into_its_due_month_needs_190_that_month_and_190_the_month_after()
    {
        // Due 15 February 2027; last paid 15 August 2026, before February began.
        var february = new BillNeed(Dollars(1140), Rates(), paidThrough: D(2026, 8, 15));
        Assert.Equal(Dollars(190), february.NeededForMonth(new YearMonth(2027, 2), Friday, Dollars(950)));
        // Paid on 15 February with 950.00 + 190.00: March begins with nothing carried and February settled.
        var march = new BillNeed(Dollars(1140), Rates(), paidThrough: D(2027, 2, 15));
        Assert.Equal(Dollars(190), march.NeededForMonth(new YearMonth(2027, 3), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_paid_a_month_late_still_needs_this_months_amount()
    {
        // 80.00 monthly on the 14th from 14 October 2026. October was allocated 80.00 but not paid, so November
        // begins with 80.00 carried and nothing settled. Paying October's bill on 5 November moves neither.
        var november = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(14)), paidThrough: D(2026, 10, 13));
        Assert.Equal(Dollars(80), november.NeededForMonth(new YearMonth(2026, 11), Friday, Dollars(80)));
        Assert.Equal(Dollars(80), november.Underfunded(new YearMonth(2026, 11), Friday, Dollars(80), allocatedInMonth: Money.Zero));
    }

    [Fact]
    public void Bill_paid_a_month_early_leaves_that_months_figure_alone_and_the_next_month_spreads_to_the_one_after()
    {
        // 600.00 every six months, due 20 June and 20 December; last paid 20 December 2026.
        var schedule = new Schedule(new MonthlyOnDay(20, everyMonths: 6, anchorMonth: new YearMonth(2027, 6)));
        var may = new BillNeed(Dollars(600), schedule, paidThrough: D(2026, 12, 20));
        // May begins with 400.00 carried: 200.00 over May and June. Paying June's bill on 28 May does not move it.
        Assert.Equal(Dollars(100), may.NeededForMonth(new YearMonth(2027, 5), Friday, Dollars(400)));
        // June begins with June settled (paid 28 May, before June) and 400 + 100 - 600 carried, which floors at
        // zero: the December bill spreads over June to December, seven months, rounded up.
        var june = new BillNeed(Dollars(600), schedule, paidThrough: D(2027, 6, 20));
        Assert.Equal(Money.FromCents(8572), june.NeededForMonth(new YearMonth(2027, 6), Friday, Dollars(-100)));
    }

    [Fact]
    public void Paid_through_may_be_any_date_such_as_the_day_before_a_never_paid_bill_starts()
    {
        // First due 14 September 2026 and never paid; the API passes the day before as paid-through.
        var bill = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(14)), D(2026, 9, 13));
        // September, October, November and December are all owed.
        Assert.Equal(Dollars(320), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
        // Seen from August, before it starts, the first due is September: two months inclusive.
        Assert.Equal(Dollars(40), bill.NeededForMonth(new YearMonth(2026, 8), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_never_paid_and_overdue_asks_for_every_occurrence_from_the_first_of_the_month()
    {
        // Due on the 2nd; nothing has ever been paid and the month is under way.
        var bill = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(2)), null);
        Assert.Equal(Dollars(80), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
        Assert.Equal(Dollars(30), bill.NeededForMonth(Dec2026, Friday, Dollars(50)));
        Assert.Equal(Money.Zero, bill.NeededForMonth(Dec2026, Friday, Dollars(500)));
    }

    [Fact]
    public void Bill_with_an_old_paid_through_date_asks_for_every_overdue_occurrence()
    {
        var bill = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(14)), D(2026, 8, 14));
        // September, October, November and December are all unpaid.
        Assert.Equal(Dollars(320), bill.NeededForMonth(Dec2026, Friday, Money.Zero));
    }

    [Fact]
    public void Fortnightly_bill_in_a_three_occurrence_month_needs_three_payments()
    {
        var fortnightly = new Schedule(new EveryNWeeks(D(2026, 10, 1), 2));
        var bill = new BillNeed(Dollars(100), fortnightly, D(2026, 9, 17));
        Assert.Equal(Dollars(300), bill.NeededForMonth(new YearMonth(2026, 10), Friday, Money.Zero));
        // Paying the 1st and 15th during October leaves October's inputs, and so its figure, as they were.
        // November begins paid through 29 October: November holds two occurrences, 12 and 26 November.
        var november = new BillNeed(Dollars(100), fortnightly, D(2026, 10, 29));
        Assert.Equal(Dollars(200), november.NeededForMonth(new YearMonth(2026, 11), Friday, Money.Zero));
    }

    [Fact]
    public void Bill_carry_over_never_reduces_the_need_below_zero_and_negative_carry_counts_as_zero()
    {
        var bill = new BillNeed(Dollars(1140), Rates(), D(2026, 8, 15));
        Assert.Equal(Money.Zero, bill.NeededForMonth(new YearMonth(2026, 9), Friday, Dollars(2000)));
        Assert.Equal(Dollars(190), bill.NeededForMonth(new YearMonth(2026, 9), Friday, Dollars(-300)));
    }

    [Fact]
    public void Bill_with_no_occurrence_left_needs_nothing()
    {
        var bill = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(14)), D(9999, 12, 14));
        Assert.Equal(Money.Zero, bill.NeededForMonth(new YearMonth(9999, 12), Friday, Money.Zero));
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
