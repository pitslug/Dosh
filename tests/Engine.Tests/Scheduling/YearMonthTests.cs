using Budgeting.Engine.Scheduling;
namespace Budgeting.Engine.Tests.Scheduling;

public class YearMonthTests
{
    [Fact]
    public void First_and_last_are_the_calendar_bounds_of_the_month()
    {
        var feb2028 = new YearMonth(2028, 2);
        Assert.Equal(new DateOnly(2028, 2, 1), feb2028.First);
        Assert.Equal(new DateOnly(2028, 2, 29), feb2028.Last);
        Assert.Equal(29, feb2028.DaysInMonth);
        Assert.Equal(28, new YearMonth(2027, 2).DaysInMonth);
    }

    [Fact]
    public void Next_and_previous_cross_year_boundaries()
    {
        Assert.Equal(new YearMonth(2027, 1), new YearMonth(2026, 12).Next);
        Assert.Equal(new YearMonth(2026, 12), new YearMonth(2027, 1).Previous);
        Assert.Equal(new YearMonth(2028, 3), new YearMonth(2026, 11).AddMonths(16));
        Assert.Equal(new YearMonth(2025, 11), new YearMonth(2026, 11).AddMonths(-12));
    }

    [Fact]
    public void Subtracting_months_gives_the_number_of_months_between_them()
    {
        Assert.Equal(14, new YearMonth(2028, 1) - new YearMonth(2026, 11));
        Assert.Equal(-1, new YearMonth(2026, 11) - new YearMonth(2026, 12));
    }

    [Fact]
    public void Comparison_orders_by_year_then_month()
    {
        var nov = new YearMonth(2026, 11);
        var jan = new YearMonth(2027, 1);
        Assert.True(nov < jan);
        Assert.True(jan > nov);
        Assert.True(nov <= new YearMonth(2026, 11));
        Assert.True(jan >= nov);
        Assert.True(nov.CompareTo(jan) < 0);
    }

    [Fact]
    public void From_date_takes_the_month_containing_the_date()
    {
        Assert.Equal(new YearMonth(2026, 12), YearMonth.From(new DateOnly(2026, 12, 31)));
        Assert.True(new YearMonth(2026, 12).Contains(new DateOnly(2026, 12, 2)));
        Assert.False(new YearMonth(2026, 12).Contains(new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void Key_round_trips_as_yyyymm()
    {
        Assert.Equal(202612, new YearMonth(2026, 12).Key);
        Assert.Equal(new YearMonth(2027, 1), YearMonth.FromKey(202701));
        Assert.ThrowsAny<ArgumentException>(() => YearMonth.FromKey(202613));
        Assert.ThrowsAny<ArgumentException>(() => YearMonth.FromKey(202600));
    }

    [Fact]
    public void Text_form_is_yyyy_dash_mm_and_parses_back()
    {
        Assert.Equal("2026-03", new YearMonth(2026, 3).ToString());
        Assert.Equal(new YearMonth(2026, 3), YearMonth.Parse("2026-03"));
        Assert.True(YearMonth.TryParse("2027-12", out var dec));
        Assert.Equal(new YearMonth(2027, 12), dec);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("2026-3")]
    [InlineData("2026-13")]
    [InlineData("2026-00")]
    [InlineData("2026/03")]
    [InlineData("26-03")]
    [InlineData("2026-03-01")]
    [InlineData("+026-03")]
    public void Malformed_text_does_not_parse(string? text)
    {
        Assert.False(YearMonth.TryParse(text, out _));
        Assert.Throws<FormatException>(() => YearMonth.Parse(text!));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10000, 1)]
    [InlineData(2026, 0)]
    [InlineData(2026, 13)]
    public void Out_of_range_year_or_month_is_rejected(int year, int month) =>
        Assert.ThrowsAny<ArgumentException>(() => new YearMonth(year, month));

    [Fact]
    public void Weekday_count_in_a_month_is_four_or_five()
    {
        Assert.Equal(4, Weekdays.CountInMonth(new YearMonth(2026, 12), DayOfWeek.Friday));
        Assert.Equal(5, Weekdays.CountInMonth(new YearMonth(2027, 1), DayOfWeek.Friday));
    }
}
