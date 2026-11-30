using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary><see cref="OccurrenceMatcher.AmountFits"/> on its own (SPEC 4.15 R2).</summary>
public class AmountBandUnitTests
{
    private static ScheduledItem Item(ScheduledKind kind, long cents) => new() { Name = "Band", Kind = kind, AmountCents = cents };

    private static Transaction Row(long cents) => new() { AmountCents = cents };

    [Fact]
    public void The_smallest_amount_never_fits_even_a_zero_amount_item()
    {
        Assert.False(OccurrenceMatcher.AmountFits(Row(long.MinValue), Item(ScheduledKind.Bill, 0)));
        Assert.False(OccurrenceMatcher.AmountFits(Row(long.MinValue), Item(ScheduledKind.Bill, 10000)));
        Assert.False(OccurrenceMatcher.AmountFits(Row(long.MinValue), Item(ScheduledKind.Pay, 0)));
    }

    [Fact]
    public void Half_to_double_both_ends_included_with_the_half_rounded_up_to_the_cent()
    {
        Assert.False(OccurrenceMatcher.AmountFits(Row(-4999), Item(ScheduledKind.Bill, 10000)));
        Assert.True(OccurrenceMatcher.AmountFits(Row(-5000), Item(ScheduledKind.Bill, 10000)));
        Assert.True(OccurrenceMatcher.AmountFits(Row(-20000), Item(ScheduledKind.Bill, 10000)));
        Assert.False(OccurrenceMatcher.AmountFits(Row(-20001), Item(ScheduledKind.Bill, 10000)));
        Assert.False(OccurrenceMatcher.AmountFits(Row(-5000), Item(ScheduledKind.Bill, 10001)));
        Assert.True(OccurrenceMatcher.AmountFits(Row(-5001), Item(ScheduledKind.Bill, 10001)));
        Assert.True(OccurrenceMatcher.AmountFits(Row(long.MaxValue), Item(ScheduledKind.Pay, 0)));
        Assert.False(OccurrenceMatcher.AmountFits(Row(long.MaxValue), Item(ScheduledKind.Pay, long.MaxValue / 2 - 1)));
    }
}
