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

    /// <summary>A history holding only a carry into the month (SPEC 2.2: weekly and monthly needs read only that).</summary>
    private static NeedHistory Carry(YearMonth month, Money carry) => new(month, month, new[] { carry }, new[] { Money.Zero });
    private static NeedHistory Nothing(YearMonth month) => Carry(month, Money.Zero);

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
        Assert.Equal(Dollars(1600), need.NeededForMonth(Dec2026, Friday, Nothing(Dec2026)));
        Assert.Equal(Dollars(2000), need.NeededForMonth(Jan2027, Friday, Nothing(Jan2027)));
    }

    [Fact]
    public void Set_aside_weekly_and_monthly_needs_ignore_carry_over()
    {
        Assert.Equal(Dollars(1600), new WeeklyNeed(Dollars(400), NeedMode.SetAside).NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(900))));
        Assert.Equal(Dollars(1600), new WeeklyNeed(Dollars(400), NeedMode.SetAside).NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(100))));
        Assert.Equal(Dollars(250), new MonthlyNeed(Dollars(250), NeedMode.SetAside).NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(900))));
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
        Assert.Equal(Dollars(1500), need.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(100))));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(2000))));
        Assert.Equal(Dollars(2000), need.NeededForMonth(Jan2027, Friday, Nothing(Jan2027)));
    }

    [Fact]
    public void Top_up_floors_a_negative_carry_at_zero()
    {
        var weekly = new WeeklyNeed(Dollars(400), NeedMode.TopUp);
        Assert.Equal(Dollars(1600), weekly.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(-300))));
        var monthly = new MonthlyNeed(Dollars(250), NeedMode.TopUp);
        Assert.Equal(Dollars(150), monthly.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(100))));
        Assert.Equal(Money.Zero, monthly.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(900))));
    }

    [Fact]
    public void Mode_changes_the_month_figure_only_not_plan_or_what_falls_due()
    {
        var topUp = new WeeklyNeed(Dollars(400), NeedMode.TopUp);
        var setAside = new WeeklyNeed(Dollars(400), NeedMode.SetAside);
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month, Scale.Year })
            Assert.Equal(setAside.PlanFigure(scale), topUp.PlanFigure(scale));
        var week = ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 2));
        Assert.Equal(setAside.DueInPeriod(week, Friday), topUp.DueInPeriod(week, Friday));
        Assert.Equal(Dollars(1500), topUp.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(100))));
        Assert.Equal(Dollars(1600), setAside.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(100))));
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
    }

    [Fact]
    public void Weekly_and_monthly_needs_read_only_the_carry_into_the_month()
    {
        // Allocations in the history play no part: only the carry into the month counts, as before.
        var history = new NeedHistory(Dec2026, Dec2026, new[] { Dollars(100) }, new[] { Dollars(900) });
        Assert.Equal(Dollars(1500), new WeeklyNeed(Dollars(400)).NeededForMonth(Dec2026, Friday, history));
        Assert.Equal(Dollars(150), new MonthlyNeed(Dollars(250)).NeededForMonth(Dec2026, Friday, history));
    }

    // ---- Underfunded ----

    [Fact]
    public void Underfunded_is_need_less_allocation_floored_at_zero()
    {
        Assert.Equal(Dollars(600), Need.Underfunded(Dollars(1600), Dollars(1000)));
        Assert.Equal(Money.Zero, Need.Underfunded(Dollars(1600), Dollars(2000)));
        var weekly = new WeeklyNeed(Dollars(400));
        Assert.Equal(Dollars(1500), weekly.Underfunded(Jan2027, Friday, Nothing(Jan2027), Dollars(500)));
        // Top up counts the carry before the allocation; set aside does not.
        Assert.Equal(Dollars(1000), weekly.Underfunded(Dec2026, Friday, Carry(Dec2026, Dollars(100)), Dollars(500)));
        var setAside = new WeeklyNeed(Dollars(400), NeedMode.SetAside);
        Assert.Equal(Dollars(1100), setAside.Underfunded(Dec2026, Friday, Carry(Dec2026, Dollars(100)), Dollars(500)));
    }
}
