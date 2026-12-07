using Budgeting.Api.BankFeed;
using Budgeting.Api.Import;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>Reading openfeed's amount strings into cents without floating point (docs/SPEC.md 4.18 "Pulling", step 3).</summary>
public class FeedAmountsTests
{
    [Theory]
    [InlineData("-12.50", -1250)]
    [InlineData("12", 1200)]
    [InlineData("+0.5", 50)]
    [InlineData("0.05", 5)]
    [InlineData("-0.01", -1)]
    [InlineData("007.10", 710)]
    [InlineData("10000000000", 1_000_000_000_000)]
    [InlineData("-10000000000.00", -1_000_000_000_000)]
    [InlineData("12.5000", 1250)]
    [InlineData("1.230", 123)]
    [InlineData("-0.010", -1)]
    [InlineData("7.000000000000000000000000000000", 700)]
    public void An_optional_sign_digits_and_at_most_two_decimals_read_as_whole_cents(string text, long cents)
    {
        Assert.True(FeedAmounts.TryParseCents(text, out var read));
        Assert.Equal(cents, read);
    }

    [Theory]
    [InlineData("1.234")]
    [InlineData("1.2301")]
    [InlineData("1.001")]
    [InlineData("1.00000000000000000000000001")]
    [InlineData("1e3")]
    [InlineData("12,50")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("-")]
    [InlineData("+")]
    [InlineData(".5")]
    [InlineData("12.")]
    [InlineData("--1")]
    [InlineData("1,000.00")]
    [InlineData("NaN")]
    [InlineData("\u0661\u0662")] // Arabic-Indic digits are digits to char.IsDigit, not to this reader
    [InlineData("10000000000.01")]
    [InlineData("-10000000000.01")]
    [InlineData("99999999999999999999999999")]
    public void Anything_else_or_beyond_the_bound_is_refused(string? text) =>
        Assert.False(FeedAmounts.TryParseCents(text, out _));

    [Fact]
    public void The_bound_is_the_importers()
    {
        Assert.True(FeedAmounts.TryParseCents((ImportPlanner.MaxCents / 100).ToString(System.Globalization.CultureInfo.InvariantCulture), out var at));
        Assert.Equal(ImportPlanner.MaxCents, at);
    }
}
