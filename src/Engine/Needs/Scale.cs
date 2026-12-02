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
    /// The former Week and Fortnight Now figure (SPEC 2.3 until 2 December 2026; the API no longer reads it, the figure is
    /// now what <see cref="PeriodFunding.Through"/> adds): what is still to allocate this month,
    /// max(0, the month's Needed - the month's allocation), split into one share per nominated weekday of the month
    /// on or after the Monday of the reference date's week (remainder cents one each to the earliest shares), and
    /// the period's figure is the sum of the shares whose weekday falls in it. A period holding none of them shows the
    /// first remaining share; when no share remains it shows all that is left.
    /// </summary>
    /// <param name="monthNeeded">The month's Needed (SPEC 2.2).</param>
    /// <param name="allocatedInMonth">What is allocated to the line in the month.</param>
    /// <param name="month">The month viewed.</param>
    /// <param name="reference">Today when the month holds today, otherwise the month's first day.</param>
    /// <param name="period">The week or fortnight shown.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    public static Money StillToAssignInPeriod(Money monthNeeded, Money allocatedInMonth, YearMonth month, DateOnly reference, DatePeriod period, DayOfWeek nominatedWeekday)
    {
        Weekdays.ValidateWeekday(nominatedWeekday, nameof(nominatedWeekday));
        var left = (monthNeeded - allocatedInMonth).ClampToZero();
        var monday = Weekdays.MondayOf(reference);
        var firstWeekday = month.First.AddDays(((int)nominatedWeekday - (int)month.First.DayOfWeek + 7) % 7);
        var remaining = Enumerable.Range(0, Weekdays.CountInMonth(month, nominatedWeekday))
            .Select(k => firstWeekday.AddDays(7 * k))
            .Where(d => d >= monday)
            .ToList();
        if (remaining.Count == 0) return left;
        var shares = left.Split(remaining.Count);
        var total = Money.Zero;
        var any = false;
        for (var k = 0; k < remaining.Count; k++)
        {
            if (!period.Contains(remaining[k])) continue;
            total += shares[k];
            any = true;
        }
        return any ? total : shares[0];
    }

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
