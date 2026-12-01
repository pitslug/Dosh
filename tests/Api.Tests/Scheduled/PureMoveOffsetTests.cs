using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// <see cref="OccurrenceMatcher.PureMoveOffset"/> on its own (SPEC 4.15 R5 step 4): worked out from the two schedule
/// definitions, and antisymmetric, so a move and its reverse compose to nothing.
/// </summary>
public class PureMoveOffsetTests
{
    private static Schedule Day(int day, int months = 1, int anchorMonth = 1) =>
        new(day == 0 ? new MonthlyLastDay(months, new YearMonth(2026, anchorMonth)) : new MonthlyOnDay(day, months, new YearMonth(2026, anchorMonth)));

    private static Schedule Weeks(int anchorDay, int n) => new(new EveryNWeeks(new DateOnly(2026, 1, 1).AddDays(anchorDay), n));

    private static void AssertAntisymmetric(IReadOnlyList<Schedule> family)
    {
        foreach (var a in family)
            foreach (var b in family)
            {
                var there = OccurrenceMatcher.PureMoveOffset(a, b);
                var back = OccurrenceMatcher.PureMoveOffset(b, a);
                Assert.NotNull(there);
                Assert.Equal(-there, back);
                if (a == b) Assert.Equal(0, there);
            }
    }

    [Fact]
    public void Monthly_days_1_to_31_and_the_last_day_are_antisymmetric() =>
        AssertAntisymmetric([.. Enumerable.Range(0, 32).Select(d => Day(d))]);

    [Fact]
    public void Quarterly_and_six_monthly_month_and_day_pairs_are_antisymmetric()
    {
        int[] days = [1, 14, 15, 16, 28, 31, 0];
        AssertAntisymmetric([.. Enumerable.Range(1, 3).SelectMany(m => days.Select(d => Day(d, 3, m)))]);
        AssertAntisymmetric([.. Enumerable.Range(1, 6).SelectMany(m => days.Select(d => Day(d, 6, m)))]);
    }

    [Fact]
    public void Weekly_and_fortnightly_anchors_are_antisymmetric()
    {
        AssertAntisymmetric([.. Enumerable.Range(0, 7).Select(d => Weeks(d, 1))]);
        AssertAntisymmetric([.. Enumerable.Range(0, 14).Select(d => Weeks(d, 2))]);
    }

    [Fact]
    public void Monthly_thresholds_are_the_same_month_to_15_days_either_way_then_the_next_or_previous_month()
    {
        Assert.Equal(15, OccurrenceMatcher.PureMoveOffset(Day(1), Day(16)));
        Assert.Equal(-15, OccurrenceMatcher.PureMoveOffset(Day(1), Day(17)));
        Assert.Equal(-15, OccurrenceMatcher.PureMoveOffset(Day(16), Day(1)));
        Assert.Equal(15, OccurrenceMatcher.PureMoveOffset(Day(17), Day(1)));
        // The last day counts as 31: to the 1st is one day later in the next month.
        Assert.Equal(1, OccurrenceMatcher.PureMoveOffset(Day(0), Day(1)));
        Assert.Equal(-1, OccurrenceMatcher.PureMoveOffset(Day(1), Day(0)));
    }

    [Fact]
    public void An_exact_half_cycle_takes_the_sign_of_the_raw_difference()
    {
        // Fortnightly anchors a week apart.
        Assert.Equal(7, OccurrenceMatcher.PureMoveOffset(Weeks(0, 2), Weeks(7, 2)));
        Assert.Equal(-7, OccurrenceMatcher.PureMoveOffset(Weeks(7, 2), Weeks(0, 2)));
        // Six-monthly, same day, three months apart: half of 186.
        Assert.Equal(93, OccurrenceMatcher.PureMoveOffset(Day(15, 6, 1), Day(15, 6, 4)));
        Assert.Equal(-93, OccurrenceMatcher.PureMoveOffset(Day(15, 6, 4), Day(15, 6, 1)));
    }

    [Fact]
    public void A_change_of_frequency_or_a_kind_with_no_nominal_position_has_no_offset()
    {
        Assert.Null(OccurrenceMatcher.PureMoveOffset(Day(14), Day(14, 3)));
        Assert.Null(OccurrenceMatcher.PureMoveOffset(Day(14), new Schedule(new MonthlyNthWeekday(WeekOfMonth.Last, DayOfWeek.Friday))));
        Assert.Null(OccurrenceMatcher.PureMoveOffset(new Schedule(new TwiceMonthly(1, 15)), new Schedule(new TwiceMonthly(5, 20))));
    }
}
