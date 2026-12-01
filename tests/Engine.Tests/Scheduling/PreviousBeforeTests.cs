using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Scheduling;

/// <summary>SPEC 2.1: the latest occurrence strictly before a date, for the cycles of SPEC 2.2.</summary>
public class PreviousBeforeTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Last_Friday_plus_five_days_before_2_December_2026_is_Wednesday_4_November()
    {
        var s = new Schedule(new MonthlyNthWeekday(WeekOfMonth.Last, DayOfWeek.Friday), offsetDays: 5);
        Assert.Equal(D(2026, 11, 4), s.PreviousBefore(D(2026, 12, 2)));
    }

    [Fact]
    public void Monthly_on_the_15th_moved_to_the_next_weekday_looks_past_a_Sunday_15th()
    {
        var s = new Schedule(new MonthlyOnDay(15), weekendRule: WeekendRule.NextWeekday);
        // 15 November 2026 is a Sunday, so that occurrence is Monday 16 November.
        Assert.Equal(D(2026, 11, 16), s.PreviousBefore(D(2026, 12, 15)));
        Assert.Equal(D(2026, 10, 15), s.PreviousBefore(D(2026, 11, 16)));
    }

    [Fact]
    public void Every_6_months_on_the_15th_before_15_February_2027_is_15_August_2026()
    {
        var s = new Schedule(new MonthlyOnDay(15, 6, new YearMonth(2027, 2)));
        Assert.Equal(D(2026, 8, 15), s.PreviousBefore(D(2027, 2, 15)));
    }

    [Fact]
    public void Fortnightly_before_an_occurrence_is_14_days_earlier()
    {
        var s = new Schedule(new EveryNWeeks(D(2026, 12, 4), 2));
        Assert.Equal(D(2026, 12, 4), s.PreviousBefore(D(2026, 12, 18)));
        Assert.Equal(D(2026, 11, 20), s.PreviousBefore(D(2026, 12, 4)));
    }

    [Fact]
    public void First_Monday_monthly_reaches_back_35_days()
    {
        var s = new Schedule(new MonthlyNthWeekday(WeekOfMonth.First, DayOfWeek.Monday));
        Assert.Equal(D(2027, 3, 1), s.PreviousBefore(D(2027, 4, 5)));
    }

    [Fact]
    public void Twice_monthly_before_the_first_day_of_a_month_is_the_second_day_of_the_month_before()
    {
        var s = new Schedule(new TwiceMonthly(1, 15));
        Assert.Equal(D(2026, 11, 15), s.PreviousBefore(D(2026, 12, 1)));
        Assert.Equal(D(2026, 12, 1), s.PreviousBefore(D(2026, 12, 2)));
    }

    [Fact]
    public void Previous_before_the_start_of_the_calendar_is_null()
    {
        var s = new Schedule(new MonthlyOnDay(15));
        Assert.Null(s.PreviousBefore(DateOnly.MinValue));
        Assert.Null(s.PreviousBefore(D(1, 1, 10)));
    }

    [Theory]
    [MemberData(nameof(Schedules))]
    public void Previous_before_agrees_with_the_occurrences_listed(Schedule s)
    {
        var all = s.Occurrences(D(2026, 1, 1), D(2028, 12, 31)).ToList();
        for (var i = 1; i < all.Count; i++)
        {
            Assert.Equal(all[i - 1], s.PreviousBefore(all[i]));
            Assert.Equal(all[i - 1], s.PreviousBefore(all[i - 1].AddDays(1)));
        }
    }

    public static IEnumerable<object[]> Schedules()
    {
        yield return new object[] { new Schedule(new MonthlyNthWeekday(WeekOfMonth.Last, DayOfWeek.Friday), 5) };
        yield return new object[] { new Schedule(new MonthlyOnDay(31, 3, new YearMonth(2026, 1)), -40, WeekendRule.PreviousWeekday) };
        yield return new object[] { new Schedule(new EveryNWeeks(D(2026, 10, 1), 2), 3, WeekendRule.NextWeekday) };
        yield return new object[] { new Schedule(new MonthlyLastDay(2, new YearMonth(2026, 2)), 2, WeekendRule.NextWeekday) };
        yield return new object[] { new Schedule(new TwiceMonthly(30, 1), 0, WeekendRule.NextWeekday) };
        yield return new object[] { new Schedule(new MonthlyNthWeekday(WeekOfMonth.First, DayOfWeek.Saturday, 12, new YearMonth(2026, 6)), 100) };
    }

    [Fact]
    public void A_stored_gap_far_above_the_bound_still_answers_every_question_without_throwing()
    {
        // The API bounds everyN at 104 weeks or 120 months for new edits; older rows may hold more (SPEC 4.9).
        var monthly = new Schedule(new MonthlyOnDay(15, 100_000, new YearMonth(2026, 12)), -3);
        var weekly = new Schedule(new EveryNWeeks(D(2026, 12, 4), 100_000), 9, WeekendRule.PreviousWeekday);
        foreach (var s in new[] { monthly, weekly })
        {
            foreach (var date in new[] { DateOnly.MinValue, D(2026, 12, 1), D(2026, 12, 20), DateOnly.MaxValue })
            {
                _ = s.PreviousBefore(date);
                _ = s.NextOnOrAfter(date);
                _ = s.Occurrences(DateOnly.MinValue, date).ToList();
            }
        }
        Assert.Equal(D(2026, 12, 12), monthly.Occurrences(D(2026, 12, 1), D(2026, 12, 31)).Single());
        Assert.Null(monthly.PreviousBefore(D(2026, 12, 1)));
    }
}
