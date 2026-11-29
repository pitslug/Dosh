using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

public class LoanMathsTests
{
    [Fact]
    public void Monthly_interest_is_balance_times_rate_over_twelve_and_the_rest_is_principal()
    {
        // 400,000.00 at 6.00%: 400,000 x 0.06 / 12 = 2,000.00 interest.
        var split = LoanMaths.SplitRepayment(Money.FromCents(400_000_00), 600, 12, Money.FromCents(2_500_00));

        Assert.Equal(Money.FromCents(2_000_00), split.Interest);
        Assert.Equal(Money.FromCents(500_00), split.Principal);
    }

    [Theory]
    // 123,456.78 at 5.50% fortnightly: 12,345,678 x 550 / 260,000 = 26,115.857... -> 26,116
    [InlineData(12_345_678, 550, 26, 26_116)]
    // 1,000.00 at 1.00% weekly: 100,000 x 100 / 520,000 = 19.23 -> 19
    [InlineData(100_000, 100, 52, 19)]
    // Exactly half a cent rounds away from zero: 1 cent x 5000 / 10,000 = 0.5 -> 1
    [InlineData(1, 5000, 1, 1)]
    [InlineData(0, 550, 12, 0)]
    public void Interest_is_rounded_half_away_from_zero(long balanceCents, int bps, int periods, long expectedInterest)
    {
        var split = LoanMaths.SplitRepayment(Money.FromCents(balanceCents), bps, periods, Money.FromCents(100_000));

        Assert.Equal(expectedInterest, split.Interest.Cents);
        Assert.Equal(100_000 - expectedInterest, split.Principal.Cents);
    }

    [Fact]
    public void A_repayment_smaller_than_the_interest_gives_negative_principal()
    {
        var split = LoanMaths.SplitRepayment(Money.FromCents(400_000_00), 600, 12, Money.FromCents(1_500_00));

        Assert.Equal(Money.FromCents(-500_00), split.Principal);
    }

    [Theory]
    [InlineData(-1, 600, 12)]
    [InlineData(100, -1, 12)]
    [InlineData(100, 600, 0)]
    public void A_negative_balance_or_rate_or_a_non_positive_period_count_throws(long balance, int bps, int periods) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LoanMaths.SplitRepayment(Money.FromCents(balance), bps, periods, Money.FromCents(100)));
}

public class RateHistoryTests
{
    private static readonly RateHistory History = new(new[]
    {
        new RateChange(new DateOnly(2026, 7, 1), 620),
        new RateChange(new DateOnly(2025, 1, 15), 550),
        new RateChange(new DateOnly(2026, 2, 1), 575),
    });

    [Theory]
    [InlineData(2025, 1, 15, 550)]
    [InlineData(2025, 12, 31, 550)]
    [InlineData(2026, 2, 1, 575)]
    [InlineData(2026, 6, 30, 575)]
    [InlineData(2026, 7, 1, 620)]
    [InlineData(2030, 1, 1, 620)]
    public void The_rate_on_a_date_is_the_latest_entry_on_or_before_it(int y, int m, int d, int expected) =>
        Assert.Equal(expected, History.RateOn(new DateOnly(y, m, d)));

    [Fact]
    public void Before_the_first_entry_there_is_no_rate() =>
        Assert.Null(History.RateOn(new DateOnly(2025, 1, 14)));

    [Fact]
    public void Two_entries_on_the_same_date_throw() =>
        Assert.Throws<ArgumentException>(() => new RateHistory(new[]
        {
            new RateChange(new DateOnly(2026, 1, 1), 500),
            new RateChange(new DateOnly(2026, 1, 1), 510),
        }));

    [Fact]
    public void A_negative_rate_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RateHistory(new[] { new RateChange(new DateOnly(2026, 1, 1), -1) }));
}
