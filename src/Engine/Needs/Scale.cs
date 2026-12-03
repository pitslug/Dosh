using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Needs;

/// <summary>The period the budget page shows figures for. A display choice only; stored amounts keep their own cadence.</summary>
public enum Scale
{
    /// <summary>Monday to Sunday. Plan figures divide the annual amount by 52.</summary>
    Week = 0,

    /// <summary>Two weeks from a Monday. Plan figures divide the annual amount by 26.</summary>
    Fortnight = 1,

    /// <summary>A calendar month. Plan figures divide the annual amount by 12.</summary>
    Month = 2,

    /// <summary>A calendar year. Plan figures are the annual amount.</summary>
    Year = 3,
}

/// <summary>A run of days, both ends included.</summary>
public readonly record struct DatePeriod
{
    /// <summary>Creates the period. The end may equal the start but not come before it.</summary>
    /// <exception cref="ArgumentException">The period ends before it starts.</exception>
    public DatePeriod(DateOnly start, DateOnly end)
    {
        if (end < start) throw new ArgumentException("The period ends before it starts.", nameof(end));
        Start = start;
        End = end;
    }

    /// <summary>The first day of the period.</summary>
    public DateOnly Start { get; }

    /// <summary>The last day of the period.</summary>
    public DateOnly End { get; }

    /// <summary>True if the date falls in the period.</summary>
    public bool Contains(DateOnly date) => date >= Start && date <= End;
}

/// <summary>Periods and Plan (averaged) figures for each <see cref="Scale"/>.</summary>
public static class ScaleMaths
{
    /// <summary>
    /// The period of the given scale that contains the reference date. Week is Monday to Sunday;
    /// Fortnight is that week plus the next; Month and Year are calendar periods.
    /// </summary>
    public static DatePeriod PeriodFor(Scale scale, DateOnly reference) => scale switch
    {
        Scale.Week => new DatePeriod(Weekdays.MondayOf(reference), Weekdays.MondayOf(reference).AddDays(6)),
        Scale.Fortnight => new DatePeriod(Weekdays.MondayOf(reference), Weekdays.MondayOf(reference).AddDays(13)),
        Scale.Month => new DatePeriod(YearMonth.From(reference).First, YearMonth.From(reference).Last),
        Scale.Year => new DatePeriod(new DateOnly(reference.Year, 1, 1), new DateOnly(reference.Year, 12, 31)),
        _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "Unknown scale."),
    };

    /// <summary>
    /// The last day "Fund this week/fortnight/month" funds through (SPEC 2.3): the end of the week or fortnight holding the
    /// reference date, or the last day of the reference date's month at Month and Year.
    /// </summary>
    public static DateOnly FundedThrough(Scale scale, DateOnly reference) => scale switch
    {
        Scale.Week or Scale.Fortnight => PeriodFor(scale, reference).End,
        Scale.Month or Scale.Year => YearMonth.From(reference).Last,
        _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "Unknown scale."),
    };

    /// <summary>How many of the scale's periods are in a year for Plan figures: 52, 26, 12 or 1.</summary>
    public static int PeriodsPerYear(Scale scale) => scale switch
    {
        Scale.Week => 52,
        Scale.Fortnight => 26,
        Scale.Month => 12,
        Scale.Year => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "Unknown scale."),
    };

    /// <summary>
    /// The Plan (averaged) figure: the amount times how often it happens in a year, divided by the scale's
    /// periods per year, rounded half away from zero once at the end.
    /// </summary>
    /// <param name="amount">The amount each time.</param>
    /// <param name="perYear">How many times a year, exactly.</param>
    /// <param name="scale">The scale to show.</param>
    public static Money PlanFigure(Money amount, Fraction perYear, Scale scale) =>
        amount.MultiplyRatio(perYear.Numerator, checked(perYear.Denominator * PeriodsPerYear(scale)));

    /// <summary>
    /// The part of a month's figure that falls in a period (SPEC 2.3). The month is split into one equal share per
    /// time the nominated weekday falls in it (4 or 5), odd cents going to the earliest shares so they add up
    /// exactly; the answer is the sum of the shares whose weekday is in the period. Weekdays outside the month
    /// take nothing from it.
    /// </summary>
    /// <param name="monthFigure">The month's figure to spread, zero or more.</param>
    /// <param name="month">The month it belongs to.</param>
    /// <param name="period">The period asked about; it may run outside the month.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    public static Money MonthShareInPeriod(Money monthFigure, YearMonth month, DatePeriod period, DayOfWeek nominatedWeekday)
    {
        var shares = monthFigure.Split(Weekdays.CountInMonth(month, nominatedWeekday));
        var firstWeekday = month.First.AddDays(((int)nominatedWeekday - (int)month.First.DayOfWeek + 7) % 7);
        var total = Money.Zero;
        for (var k = 0; k < shares.Length; k++)
            if (period.Contains(firstWeekday.AddDays(7 * k))) total += shares[k];
        return total;
    }
}
