using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Scheduling;

public class ScheduleTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static Schedule LastFridayPlusFive() =>
        new(new MonthlyNthWeekday(WeekOfMonth.Last, DayOfWeek.Friday), offsetDays: 5);

    private static List<DateOnly> InMonth(Schedule s, int year, int month)
    {
        var ym = new YearMonth(year, month);
        return s.Occurrences(ym.First, ym.Last).ToList();
    }

    // ---- Required tests from spec 2.1 ----

    [Fact]
    public void Last_Friday_plus_five_days_lands_on_the_Wednesday_after_and_can_cross_into_next_month()
    {
        var pay = LastFridayPlusFive();
        var dates = pay.Occurrences(D(2026, 11, 28), D(2027, 3, 15)).ToList();
        Assert.Equal(new[] { D(2026, 12, 2), D(2026, 12, 30), D(2027, 2, 3), D(2027, 3, 3) }, dates);
        Assert.All(dates, d => Assert.Equal(DayOfWeek.Wednesday, d.DayOfWeek));
    }

    [Fact]
    public void Last_Friday_plus_five_days_has_gaps_of_four_or_five_weeks()
    {
        var dates = LastFridayPlusFive().Occurrences(D(2026, 1, 1), D(2028, 12, 31)).ToList();
        for (int i = 1; i < dates.Count; i++)
        {
            int gap = dates[i].DayNumber - dates[i - 1].DayNumber;
            Assert.True(gap == 28 || gap == 35, $"gap {gap} between {dates[i - 1]} and {dates[i]}");
        }
    }

    [Fact]
    public void Last_Friday_plus_five_days_asked_for_December_2026_returns_both_2_and_30_December()
    {
        Assert.Equal(new[] { D(2026, 12, 2), D(2026, 12, 30) }, InMonth(LastFridayPlusFive(), 2026, 12));
        Assert.Empty(InMonth(LastFridayPlusFive(), 2027, 1));
    }

    [Fact]
    public void Last_Friday_plus_five_days_crosses_a_year_boundary()
    {
        // Last Friday of December 2027 is the 31st, so the pay lands on 5 January 2028.
        Assert.Equal(new[] { D(2028, 1, 5) }, InMonth(LastFridayPlusFive(), 2028, 1));
        Assert.Equal(new[] { D(2027, 12, 1) }, InMonth(LastFridayPlusFive(), 2027, 12));
    }

    [Fact]
    public void Fortnightly_from_an_anchor_puts_three_occurrences_in_some_months()
    {
        var s = new Schedule(new EveryNWeeks(D(2026, 10, 1), 2));
        Assert.Equal(new[] { D(2026, 10, 1), D(2026, 10, 15), D(2026, 10, 29) }, InMonth(s, 2026, 10));
        Assert.Equal(2, InMonth(s, 2026, 11).Count);
    }

    [Fact]
    public void Every_n_weeks_also_runs_backwards_from_the_anchor()
    {
        var s = new Schedule(new EveryNWeeks(D(2026, 10, 1), 2));
        Assert.Equal(new[] { D(2026, 9, 3), D(2026, 9, 17) }, InMonth(s, 2026, 9));
    }

    [Fact]
    public void Monthly_on_the_14th()
    {
        var s = new Schedule(new MonthlyOnDay(14));
        Assert.Equal(new[] { D(2026, 12, 14), D(2027, 1, 14), D(2027, 2, 14) },
            s.Occurrences(D(2026, 12, 1), D(2027, 2, 28)));
    }

    [Fact]
    public void Monthly_on_the_31st_clamps_to_the_last_day_of_shorter_months()
    {
        var s = new Schedule(new MonthlyOnDay(31));
        Assert.Equal(new[] { D(2026, 4, 30) }, InMonth(s, 2026, 4));
        Assert.Equal(new[] { D(2027, 2, 28) }, InMonth(s, 2027, 2));
        Assert.Equal(new[] { D(2028, 2, 29) }, InMonth(s, 2028, 2));
        Assert.Equal(new[] { D(2026, 5, 31) }, InMonth(s, 2026, 5));
    }

    [Fact]
    public void Every_six_months_uses_the_anchor_month_to_pick_the_months()
    {
        var s = new Schedule(new MonthlyOnDay(15, everyMonths: 6, anchorMonth: new YearMonth(2027, 2)));
        Assert.Equal(new[] { D(2026, 2, 15), D(2026, 8, 15), D(2027, 2, 15), D(2027, 8, 15), D(2028, 2, 15) },
            s.Occurrences(D(2026, 1, 1), D(2028, 6, 30)));
    }

    [Fact]
    public void Yearly_is_monthly_on_day_with_twelve_months()
    {
        var s = new Schedule(new MonthlyOnDay(29, everyMonths: 12, anchorMonth: new YearMonth(2028, 2)));
        Assert.Equal(new[] { D(2027, 2, 28), D(2028, 2, 29), D(2029, 2, 28) },
            s.Occurrences(D(2027, 1, 1), D(2029, 12, 31)));
    }

    [Fact]
    public void Weekend_rule_previous_weekday_moves_a_Saturday_back_into_the_previous_month()
    {
        // 1 August 2026 is a Saturday, so it moves to Friday 31 July.
        var s = new Schedule(new MonthlyOnDay(1), weekendRule: WeekendRule.PreviousWeekday);
        Assert.Equal(new[] { D(2026, 7, 1), D(2026, 7, 31) }, InMonth(s, 2026, 7));
        Assert.Empty(InMonth(s, 2026, 8));
        Assert.Equal(new[] { D(2026, 9, 1) }, InMonth(s, 2026, 9));
    }

    [Fact]
    public void Weekend_rule_next_weekday_moves_a_Saturday_forward_into_the_next_month()
    {
        // 31 October 2026 is a Saturday, so it moves to Monday 2 November.
        var s = new Schedule(new MonthlyOnDay(31), weekendRule: WeekendRule.NextWeekday);
        Assert.Empty(InMonth(s, 2026, 10));
        Assert.Equal(new[] { D(2026, 11, 2), D(2026, 11, 30) }, InMonth(s, 2026, 11));
    }

    [Fact]
    public void Weekend_rule_moves_a_Sunday_to_Friday_or_Monday()
    {
        // 2 August 2026 is a Sunday.
        var back = new Schedule(new MonthlyOnDay(2), weekendRule: WeekendRule.PreviousWeekday);
        var fwd = new Schedule(new MonthlyOnDay(2), weekendRule: WeekendRule.NextWeekday);
        Assert.Equal(new[] { D(2026, 7, 31) }, back.Occurrences(D(2026, 7, 15), D(2026, 8, 15)));
        Assert.Equal(new[] { D(2026, 8, 3) }, fwd.Occurrences(D(2026, 7, 15), D(2026, 8, 15)));
    }

    [Fact]
    public void Weekend_rule_applies_after_the_offset()
    {
        // 15 November 2026 is a Sunday; minus one is Saturday the 14th, which moves to Monday the 16th.
        // (Applying the weekend rule first would give Sunday the 15th.)
        var s = new Schedule(new MonthlyOnDay(15), offsetDays: -1, weekendRule: WeekendRule.NextWeekday);
        Assert.Equal(new[] { D(2026, 11, 16) }, InMonth(s, 2026, 11));
        // 15 August 2026 is a Saturday, minus one is Friday 14 August.
        Assert.Equal(new[] { D(2026, 8, 14) }, InMonth(s, 2026, 8));
    }

    [Fact]
    public void A_negative_offset_moves_a_date_back_across_a_year_boundary()
    {
        var s = new Schedule(new MonthlyOnDay(1), offsetDays: -3);
        Assert.Equal(new[] { D(2026, 12, 29) }, InMonth(s, 2026, 12));
        Assert.Equal(new[] { D(2027, 1, 29) }, InMonth(s, 2027, 1));
    }

    [Fact]
    public void Two_base_dates_moved_onto_the_same_weekday_give_one_occurrence()
    {
        // 1 and 2 August 2026 are Saturday and Sunday; both move to Monday 3 August.
        var s = new Schedule(new TwiceMonthly(1, 2), weekendRule: WeekendRule.NextWeekday);
        Assert.Equal(new[] { D(2026, 8, 3) }, s.Occurrences(D(2026, 8, 1), D(2026, 8, 10)));
    }

    [Fact]
    public void Twice_monthly_gives_both_days_in_order_and_clamps()
    {
        var s = new Schedule(new TwiceMonthly(30, 15));
        Assert.Equal(new[] { D(2027, 2, 15), D(2027, 2, 28) }, InMonth(s, 2027, 2));
        Assert.Equal(new[] { D(2027, 3, 15), D(2027, 3, 30) }, InMonth(s, 2027, 3));
    }

    [Fact]
    public void Twice_monthly_days_that_clamp_to_the_same_date_give_one_occurrence()
    {
        var s = new Schedule(new TwiceMonthly(30, 31));
        Assert.Equal(new[] { D(2027, 2, 28) }, InMonth(s, 2027, 2));
        Assert.Equal(new[] { D(2027, 3, 30), D(2027, 3, 31) }, InMonth(s, 2027, 3));
    }

    [Fact]
    public void Monthly_last_day_every_three_months()
    {
        var s = new Schedule(new MonthlyLastDay(everyMonths: 3, anchorMonth: new YearMonth(2027, 2)));
        Assert.Equal(new[] { D(2026, 11, 30), D(2027, 2, 28), D(2027, 5, 31) },
            s.Occurrences(D(2026, 10, 1), D(2027, 7, 31)));
    }

    [Fact]
    public void Nth_weekday_picks_the_second_Tuesday()
    {
        var s = new Schedule(new MonthlyNthWeekday(WeekOfMonth.Second, DayOfWeek.Tuesday));
        Assert.Equal(new[] { D(2026, 12, 8), D(2027, 1, 12) }, s.Occurrences(D(2026, 12, 1), D(2027, 1, 31)));
    }

    // ---- Next occurrence ----

    [Fact]
    public void Next_on_or_after_includes_the_day_itself_and_from_the_day_after_gives_the_next()
    {
        var pay = LastFridayPlusFive();
        Assert.Equal(D(2026, 12, 2), pay.NextOnOrAfter(D(2026, 12, 2)));
        Assert.Equal(D(2026, 12, 30), pay.NextOnOrAfter(D(2026, 12, 3)));
        Assert.Equal(D(2026, 12, 2), pay.NextOnOrAfter(D(2026, 11, 27)));
    }

    [Fact]
    public void Next_on_or_after_at_the_end_of_the_calendar_is_none()
    {
        var s = new Schedule(new MonthlyOnDay(14));
        Assert.Null(s.NextOnOrAfter(D(9999, 12, 15)));
        Assert.Null(s.NextOnOrAfter(DateOnly.MaxValue));
    }

    [Fact]
    public void Asking_for_one_month_does_not_walk_from_a_distant_anchor()
    {
        var weekly = new Schedule(new EveryNWeeks(D(1, 1, 1), 1), offsetDays: 5);
        var monthly = new Schedule(new MonthlyOnDay(3, everyMonths: 1, anchorMonth: new YearMonth(1, 1)));
        // 1 January 0001 is a Monday, so plus five days is a Saturday.
        Assert.Equal(4, weekly.Occurrences(D(2026, 12, 1), D(2026, 12, 31)).Count());
        Assert.Single(monthly.Occurrences(D(2026, 12, 1), D(2026, 12, 31)));
        // An open-ended request is lazy: taking three items finishes.
        Assert.Equal(3, weekly.Occurrences(D(2026, 12, 1), DateOnly.MaxValue).Take(3).Count());
    }

    // ---- Occurrences per year ----

    [Fact]
    public void Occurrences_per_year_is_an_exact_fraction()
    {
        Assert.Equal(new Fraction(52, 1), new Schedule(new EveryNWeeks(D(2026, 1, 1), 1)).OccurrencesPerYear);
        Assert.Equal(new Fraction(26, 1), new Schedule(new EveryNWeeks(D(2026, 1, 1), 2)).OccurrencesPerYear);
        Assert.Equal(new Fraction(52, 3), new Schedule(new EveryNWeeks(D(2026, 1, 1), 3)).OccurrencesPerYear);
        Assert.Equal(new Fraction(2, 1),
            new Schedule(new MonthlyOnDay(1, 6, new YearMonth(2026, 1))).OccurrencesPerYear);
        Assert.Equal(new Fraction(12, 5),
            new Schedule(new MonthlyLastDay(5, new YearMonth(2026, 1))).OccurrencesPerYear);
        Assert.Equal(new Fraction(12, 1), LastFridayPlusFive().OccurrencesPerYear);
        Assert.Equal(new Fraction(24, 1), new Schedule(new TwiceMonthly(1, 15)).OccurrencesPerYear);
    }

    [Fact]
    public void Fraction_is_reduced_with_a_positive_denominator()
    {
        var f = new Fraction(6, -4);
        Assert.Equal(-3, f.Numerator);
        Assert.Equal(2, f.Denominator);
        Assert.Equal("-3/2", f.ToString());
        Assert.ThrowsAny<ArgumentException>(() => new Fraction(1, 0));
    }

    // ---- Validation ----

    [Fact]
    public void Nonsense_parameters_are_rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new EveryNWeeks(D(2026, 1, 1), 0));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyOnDay(0));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyOnDay(32));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyOnDay(5, everyMonths: 0));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyOnDay(5, everyMonths: 3));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyLastDay(everyMonths: -1));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyNthWeekday((WeekOfMonth)7, DayOfWeek.Friday));
        Assert.ThrowsAny<ArgumentException>(() => new MonthlyNthWeekday(WeekOfMonth.First, (DayOfWeek)9));
        Assert.ThrowsAny<ArgumentException>(() => new TwiceMonthly(15, 15));
        Assert.ThrowsAny<ArgumentException>(() => new TwiceMonthly(0, 15));
        Assert.ThrowsAny<ArgumentException>(() => new TwiceMonthly(1, 32));
        Assert.ThrowsAny<ArgumentException>(() => new Schedule(new MonthlyOnDay(1), weekendRule: (WeekendRule)5));
        Assert.ThrowsAny<ArgumentException>(() => new Schedule(null!));
        Assert.ThrowsAny<ArgumentException>(() =>
            new Schedule(new MonthlyOnDay(1)).Occurrences(D(2026, 2, 1), D(2026, 1, 1)));
    }

    // ---- Properties over many schedules ----

    public static IEnumerable<object[]> AssortedSchedules()
    {
        yield return new object[] { LastFridayPlusFive() };
        yield return new object[] { new Schedule(new EveryNWeeks(D(2026, 10, 1), 2), 3, WeekendRule.NextWeekday) };
        yield return new object[] { new Schedule(new EveryNWeeks(D(2030, 6, 6), 4), -10) };
        yield return new object[] { new Schedule(new MonthlyOnDay(31), 0, WeekendRule.PreviousWeekday) };
        yield return new object[] { new Schedule(new MonthlyOnDay(1), -1, WeekendRule.NextWeekday) };
        yield return new object[] { new Schedule(new MonthlyOnDay(15, 6, new YearMonth(2027, 2)), 40) };
        yield return new object[] { new Schedule(new MonthlyLastDay(1, null), 1, WeekendRule.PreviousWeekday) };
        yield return new object[] { new Schedule(new MonthlyNthWeekday(WeekOfMonth.First, DayOfWeek.Monday), -35) };
        yield return new object[] { new Schedule(new TwiceMonthly(1, 2), 0, WeekendRule.NextWeekday) };
        yield return new object[] { new Schedule(new TwiceMonthly(31, 16), 0, WeekendRule.PreviousWeekday) };
    }

    [Theory]
    [MemberData(nameof(AssortedSchedules))]
    public void Occurrences_are_strictly_ascending_and_inside_the_window(Schedule s)
    {
        var from = D(2026, 3, 7);
        var to = D(2029, 8, 19);
        var dates = s.Occurrences(from, to).ToList();
        Assert.NotEmpty(dates);
        Assert.All(dates, d => Assert.InRange(d, from, to));
        for (int i = 1; i < dates.Count; i++) Assert.True(dates[i] > dates[i - 1]);
        if (s.WeekendRule != WeekendRule.None)
            Assert.All(dates, d => Assert.True(d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)));
    }

    [Theory]
    [MemberData(nameof(AssortedSchedules))]
    public void Monthly_windows_that_tile_a_year_give_the_same_dates_as_the_whole_year(Schedule s)
    {
        foreach (int year in new[] { 2026, 2027, 2028 })
        {
            var whole = s.Occurrences(D(year, 1, 1), D(year, 12, 31)).ToList();
            var tiled = Enumerable.Range(1, 12).SelectMany(m => InMonth(s, year, m)).ToList();
            Assert.Equal(whole, tiled);
        }
    }

    [Theory]
    [MemberData(nameof(AssortedSchedules))]
    public void Single_day_windows_agree_with_the_whole_window(Schedule s)
    {
        var from = D(2026, 11, 1);
        var to = D(2027, 2, 28);
        var whole = s.Occurrences(from, to).ToList();
        var daily = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1)) daily.AddRange(s.Occurrences(d, d));
        Assert.Equal(whole, daily);
    }

    [Theory]
    [MemberData(nameof(AssortedSchedules))]
    public void Next_on_or_after_is_the_first_occurrence_in_an_open_window(Schedule s)
    {
        var from = D(2026, 12, 20);
        Assert.Equal(s.Occurrences(from, D(2030, 1, 1)).First(), s.NextOnOrAfter(from));
    }
}
