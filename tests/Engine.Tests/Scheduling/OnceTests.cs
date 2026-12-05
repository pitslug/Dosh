using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Scheduling;

/// <summary>SPEC 2.1: a schedule that does not repeat falls on its one date and on no other.</summary>
public class OnceTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static readonly Schedule OneOff = new(new Once(new DateOnly(2027, 6, 15)));

    [Fact]
    public void A_one_off_falls_on_its_date_and_on_no_other()
    {
        Assert.Equal([D(2027, 6, 15)], OneOff.Occurrences(DateOnly.MinValue, DateOnly.MaxValue).ToList());
        Assert.Empty(OneOff.Occurrences(D(2027, 6, 16), D(2099, 1, 1)));
        Assert.Empty(OneOff.Occurrences(D(2020, 1, 1), D(2027, 6, 14)));
        Assert.Equal([D(2027, 6, 15)], OneOff.Occurrences(D(2027, 6, 15), D(2027, 6, 15)).ToList());
    }

    [Fact]
    public void Its_next_date_is_the_date_until_it_passes_and_then_there_is_none()
    {
        Assert.Equal(D(2027, 6, 15), OneOff.NextOnOrAfter(D(2026, 12, 6)));
        Assert.Equal(D(2027, 6, 15), OneOff.NextOnOrAfter(D(2027, 6, 15)));
        Assert.Null(OneOff.NextOnOrAfter(D(2027, 6, 16)));
        Assert.Null(OneOff.NextAfter(D(2027, 6, 15)));
    }

    [Fact]
    public void Nothing_falls_before_its_date_and_it_happens_no_times_a_year()
    {
        Assert.Null(OneOff.PreviousBefore(D(2027, 6, 15)));
        Assert.Null(OneOff.PreviousBefore(DateOnly.MinValue));
        Assert.Equal(new Fraction(0, 1), OneOff.OccurrencesPerYear);
    }

    [Fact]
    public void Its_date_is_its_own_base_and_no_other_date_has_one()
    {
        Assert.Equal(D(2027, 6, 15), OneOff.BaseOf(D(2027, 6, 15)));
        Assert.Null(OneOff.BaseOf(D(2027, 6, 16)));
        Assert.Null(OneOff.BaseOf(DateOnly.MinValue));
        Assert.Null(OneOff.BaseOf(DateOnly.MaxValue));
    }

    [Fact]
    public void A_one_off_at_the_ends_of_the_calendar_never_throws()
    {
        var first = new Schedule(new Once(DateOnly.MinValue));
        var last = new Schedule(new Once(DateOnly.MaxValue));
        Assert.Equal(DateOnly.MinValue, first.NextOnOrAfter(DateOnly.MinValue));
        Assert.Equal(DateOnly.MaxValue, last.NextOnOrAfter(D(2027, 1, 1)));
        Assert.Null(last.PreviousBefore(DateOnly.MaxValue));
        Assert.Equal(DateOnly.MaxValue, last.BaseOf(DateOnly.MaxValue));
    }
}
