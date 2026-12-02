using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Scheduling;

/// <summary>SPEC 2.1: the pattern's own date of an occurrence, before the offset and the weekend rule moved it.</summary>
public class BaseOfTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void A_date_with_no_offset_or_weekend_rule_is_its_own_base_and_a_month_end_clamp_is_part_of_the_pattern()
    {
        var s = new Schedule(new MonthlyOnDay(31));
        Assert.Equal(D(2027, 2, 28), s.BaseOf(D(2027, 2, 28)));
        Assert.Equal(D(2026, 12, 31), s.BaseOf(D(2026, 12, 31)));
    }

    [Fact]
    public void The_18th_moved_to_Monday_the_20th_has_the_18th_as_its_base()
    {
        // 18 September 2027 is a Saturday.
        var s = new Schedule(new MonthlyOnDay(18), weekendRule: WeekendRule.NextWeekday);
        Assert.Equal(D(2027, 9, 18), s.BaseOf(D(2027, 9, 20)));
    }

    [Fact]
    public void Last_Friday_plus_five_days_on_2_December_2026_has_27_November_as_its_base()
    {
        var s = new Schedule(new MonthlyNthWeekday(WeekOfMonth.Last, DayOfWeek.Friday), offsetDays: 5);
        Assert.Equal(D(2026, 11, 27), s.BaseOf(D(2026, 12, 2)));
    }

    [Fact]
    public void A_date_the_schedule_does_not_fall_on_has_no_base()
    {
        var s = new Schedule(new MonthlyOnDay(15), offsetDays: 3);
        Assert.Null(s.BaseOf(D(2026, 12, 15)));
        Assert.Null(s.BaseOf(DateOnly.MinValue));
        Assert.Null(s.BaseOf(DateOnly.MaxValue));
    }
}
