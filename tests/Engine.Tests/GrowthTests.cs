namespace Budgeting.Engine.Tests;

/// <summary>
/// Growth a year (docs/SPEC.md 4.29): the yearly rate at which a value grown as the loan simulator grows a property
/// (compounding on each anniversary, a straight line between them) comes nearest to a later value.
/// </summary>
public class GrowthTests
{
    private static DateOnly D(string date) => DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);

    private static int? Rate(long from, long to, string fromDate, string toDate) =>
        Growth.AnnualRateBp(from, to, D(fromDate), D(toDate));

    [Fact]
    public void Equal_values_a_year_apart_grow_at_nothing() =>
        Assert.Equal(0, Rate(61_000_000, 61_000_000, "2025-03-01", "2026-03-01"));

    [Fact]
    public void Exactly_doubling_over_one_year_is_ten_thousand_basis_points() =>
        Assert.Equal(10_000, Rate(100_000, 200_000, "2025-01-01", "2026-01-01"));

    [Fact]
    public void Doubling_over_two_years_compounds_on_the_anniversary() =>
        // 1.4142^2 = 2: about 41.42% a year, not 50%.
        Assert.Equal(4_142, Rate(100_000, 200_000, "2024-01-01", "2026-01-01"));

    [Fact]
    public void A_rise_within_the_first_year_is_a_straight_line()
    {
        // 182 days: 100,000 x (1 + g x 182 / 365) = 105,000 gives g = 1,002.7 basis points.
        Assert.Equal(1_003, Rate(100_000, 105_000, "2025-01-01", "2025-07-02"));
        Assert.Equal(105_001, Growth.ValueAt(100_000, 1_003, D("2025-01-01"), D("2025-07-02")));
    }

    [Fact]
    public void A_fall_is_a_negative_rate() =>
        Assert.Equal(-1_000, Rate(100_000, 90_000, "2025-01-01", "2026-01-01"));

    [Fact]
    public void A_house_bought_in_2018_grew_298_basis_points_a_year_to_september_2026()
    {
        var from = D("2018-05-14");
        var to = D("2026-09-30");
        Assert.Equal(298, Growth.AnnualRateBp(61_000_000, 78_000_000, from, to));

        // Fed back through the growth rule: eight anniversaries, then 139 days in a straight line.
        // 297 gives 77,965,060 (34,940 short), 298 gives 78,028,591 (28,591 over), 299 gives 78,092,169 (92,169 over).
        Assert.Equal(77_965_060, Growth.ValueAt(61_000_000, 297, from, to));
        Assert.Equal(78_028_591, Growth.ValueAt(61_000_000, 298, from, to));
        Assert.Equal(78_092_169, Growth.ValueAt(61_000_000, 299, from, to));
    }

    [Fact]
    public void Of_rates_equally_near_the_one_nearest_zero_is_taken()
    {
        // 100 cents to 101 over a year: every rate from 50 to 149 bp gives 101 (half away from zero); 50 is nearest zero.
        Assert.Equal(50, Rate(100, 101, "2025-01-01", "2026-01-01"));
        // 100 cents to 99: every rate from -150 to -51 bp gives 99; -51 is nearest zero.
        Assert.Equal(-51, Rate(100, 99, "2025-01-01", "2026-01-01"));
    }

    [Fact]
    public void An_unchanged_value_grows_at_nothing_however_small_or_short()
    {
        // 1 cent over a year: every rate from -5,000 to 4,999 bp leaves 1 cent.
        Assert.Equal(0, Rate(1, 1, "2025-01-01", "2026-01-01"));
        // $1,000.00 over 10 days: -1 bp moves it by 0.27 cents, which rounds away.
        Assert.Equal(0, Rate(100_000, 100_000, "2026-01-01", "2026-01-11"));
    }

    [Fact]
    public void A_rise_reached_only_at_the_top_of_the_range_is_that_rate() =>
        // 101x in a year is exactly 1,000,000 bp: a rate reaches it, so it is said.
        Assert.Equal(1_000_000, Rate(1_000_000, 101_000_000, "2025-01-01", "2026-01-01"));

    [Fact]
    public void A_value_grown_to_nothing_is_minus_ten_thousand() =>
        Assert.Equal(-10_000, Rate(100_000, 0, "2025-01-01", "2026-01-01"));

    [Theory]
    [InlineData("2026-01-01", "2026-01-01")]
    [InlineData("2026-01-02", "2026-01-01")]
    public void There_is_no_rate_unless_the_later_date_is_after_the_earlier(string fromDate, string toDate) =>
        Assert.Null(Rate(100_000, 110_000, fromDate, toDate));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void There_is_no_rate_from_nothing_or_less(long from) =>
        Assert.Null(Rate(from, 110_000, "2025-01-01", "2026-01-01"));

    [Fact]
    public void There_is_no_rate_to_less_than_nothing() =>
        Assert.Null(Rate(100_000, -1, "2025-01-01", "2026-01-01"));

    [Fact]
    public void A_rise_no_rate_up_to_the_top_of_the_range_reaches_has_no_rate()
    {
        // $1.00 to $2.00 in a day: even 1,000,000 bp adds only 27 cents in a day.
        Assert.Null(Rate(100, 200, "2026-01-01", "2026-01-02"));
        // 1 cent to $10 billion in one day.
        Assert.Null(Rate(1, 1_000_000_000_000, "2026-01-01", "2026-01-02"));
    }

    [Fact]
    public void A_rise_just_inside_the_top_of_the_range_has_a_rate() =>
        // 100x in a year is 990,000 bp; the search reaches 1,000,000 (101x).
        Assert.Equal(990_000, Rate(100_000, 10_000_000, "2025-01-01", "2026-01-01"));

    [Theory]
    [InlineData(1_000_000_000_000, 1_000_000_000_000)]
    [InlineData(100_000_000, 1_000_000_000_000)]
    [InlineData(1_000_000_000_000, 1)]
    public void The_largest_amounts_over_the_longest_span_do_not_overflow(long from, long to)
    {
        // Eleven centuries of anniversaries at up to 101x a year are searched without overflowing.
        var rate = Growth.AnnualRateBp(from, to, D("1900-01-01"), D("2999-12-31"));
        if (from == to) Assert.Equal(0, rate);
        else if (to > from) Assert.InRange(rate!.Value, 1, 999_999);
        else Assert.InRange(rate!.Value, -10_000, -1);
    }

    [Fact]
    public void Anniversaries_of_29_February_fall_on_28_February_in_other_years()
    {
        // Compounded on 28 February 2025 (no straight line after it), so a rate of 10% reads exactly 110% that day.
        Assert.Equal(110_000, Growth.ValueAt(100_000, 1_000, D("2024-02-29"), D("2025-02-28")));
        Assert.Equal(1_000, Rate(100_000, 110_000, "2024-02-29", "2025-02-28"));
    }

    [Fact]
    public void The_value_at_a_date_rounds_each_anniversary_to_the_cent_half_away_from_zero()
    {
        // 333 x 1.0015 = 333.4995 rounds to 333; then 333 x 1.0015 again = 333.4995, 333.
        Assert.Equal(333, Growth.ValueAt(333, 15, D("2024-01-01"), D("2026-01-01")));
        // 1,000 x 1.0005 = 1,000.5 rounds up to 1,001.
        Assert.Equal(1_001, Growth.ValueAt(1_000, 5, D("2025-01-01"), D("2026-01-01")));
    }
}
