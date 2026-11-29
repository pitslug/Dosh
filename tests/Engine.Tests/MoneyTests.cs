namespace Budgeting.Engine.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData(100, 1, 3, 33)]
    [InlineData(200, 1, 3, 67)]
    [InlineData(-200, 1, 3, -67)]
    [InlineData(5, 1, 2, 3)]
    [InlineData(-5, 1, 2, -3)]
    [InlineData(40000, 52, 12, 173333)]
    public void MultiplyRatio_rounds_half_away_from_zero(long cents, long num, long den, long expected) =>
        Assert.Equal(expected, new Money(cents).MultiplyRatio(num, den).Cents);

    [Fact]
    public void Split_adds_up_to_the_total()
    {
        var parts = new Money(100).Split(3);
        Assert.Equal(new long[] { 34, 33, 33 }, parts.Select(p => p.Cents));
        Assert.Equal(-100, new Money(-100).Split(3).Sum(p => p.Cents));
    }

    [Theory]
    [InlineData(114000, 6, 19000)]
    [InlineData(100, 3, 34)]
    [InlineData(0, 3, 0)]
    public void DivideCeiling_rounds_up(long cents, long divisor, long expected) =>
        Assert.Equal(expected, new Money(cents).DivideCeiling(divisor).Cents);
}
