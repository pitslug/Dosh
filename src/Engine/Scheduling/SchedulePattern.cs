namespace Budgeting.Engine.Scheduling;

/// <summary>
/// The base pattern of a <see cref="Schedule"/>, before any day offset or weekend rule is applied.
/// The concrete patterns are <see cref="EveryNWeeks"/>, <see cref="MonthlyOnDay"/>, <see cref="MonthlyLastDay"/>,
/// <see cref="MonthlyNthWeekday"/>, <see cref="TwiceMonthly"/> and <see cref="Once"/>. Each checks its parameters when created.
/// </summary>
public abstract record SchedulePattern
{
    private protected SchedulePattern() { }

    /// <summary>How many base dates the pattern produces in a year, exactly.</summary>
    public abstract Fraction OccurrencesPerYear { get; }

    /// <summary>
    /// The longest gap in days between two base dates (SPEC 2.1): 7n for every n weeks, 31n + 7 for the monthly kinds
    /// (an nth weekday can fall five weeks after the last), 31 for twice monthly. Worked out in 64-bit, so a stored n
    /// far above the API's bound cannot overflow.
    /// </summary>
    internal abstract long LongestGapDays { get; }

    /// <summary>
    /// The base dates between the two dates inclusive, ascending, without duplicates. Must start near
    /// <paramref name="fromInclusive"/> rather than walking from the anchor, and must be lazy.
    /// </summary>
    internal abstract IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive);

    internal static void RequireDay(int day, string paramName)
    {
        if (day < 1 || day > 31) throw new ArgumentOutOfRangeException(paramName, day, "Day must be 1 to 31.");
    }

    internal static YearMonth? RequireMonthCycle(int everyMonths, YearMonth? anchorMonth)
    {
        if (everyMonths < 1) throw new ArgumentOutOfRangeException(nameof(everyMonths), everyMonths, "Every n months needs n of at least 1.");
        if (everyMonths > 1 && anchorMonth is null)
            throw new ArgumentException("A cycle longer than one month needs an anchor month to fix which months count.", nameof(anchorMonth));
        if (anchorMonth is { } a && a == default)
            throw new ArgumentException("The anchor month is not a valid month.", nameof(anchorMonth));
        return everyMonths == 1 ? null : anchorMonth;
    }

    /// <summary>
    /// The months touched by the range that belong to an every-n-months cycle anchored on a month, ascending.
    /// </summary>
    internal static IEnumerable<YearMonth> CycleMonths(DateOnly fromInclusive, DateOnly toInclusive, int everyMonths, YearMonth? anchorMonth)
    {
        var month = YearMonth.From(fromInclusive);
        var last = YearMonth.From(toInclusive);
        if (anchorMonth is { } anchor)
        {
            int behind = ((month - anchor) % everyMonths + everyMonths) % everyMonths;
            if (behind != 0)
            {
                int ahead = everyMonths - behind;
                if (last - month < ahead) yield break;
                month = month.AddMonths(ahead);
            }
        }
        while (true)
        {
            yield return month;
            if (last - month < everyMonths) yield break;
            month = month.AddMonths(everyMonths);
        }
    }

    internal static DateOnly ClampedDay(YearMonth month, int day) => new(month.Year, month.Month, Math.Min(day, month.DaysInMonth));
}

/// <summary>
/// Every n weeks from an anchor date: the anchor, anchor + 7n days, and so on, and also backwards from the anchor.
/// Weekly is n = 1, fortnightly n = 2, four-weekly n = 4.
/// </summary>
public sealed record EveryNWeeks : SchedulePattern
{
    /// <summary>Creates the pattern.</summary>
    /// <param name="anchor">Any date the schedule falls on.</param>
    /// <param name="weeks">The gap in weeks, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weeks"/> is less than 1.</exception>
    public EveryNWeeks(DateOnly anchor, int weeks)
    {
        if (weeks < 1) throw new ArgumentOutOfRangeException(nameof(weeks), weeks, "Every n weeks needs n of at least 1.");
        Anchor = anchor;
        Weeks = weeks;
    }

    /// <summary>A date the schedule falls on.</summary>
    public DateOnly Anchor { get; }

    /// <summary>The gap between dates, in weeks.</summary>
    public int Weeks { get; }

    /// <summary>52/n.</summary>
    public override Fraction OccurrencesPerYear => new(52, Weeks);

    internal override long LongestGapDays => 7L * Weeks;

    internal override IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive)
    {
        long period = 7L * Weeks;
        long sinceAnchor = fromInclusive.DayNumber - (long)Anchor.DayNumber;
        long steps = sinceAnchor >= 0 ? (sinceAnchor + period - 1) / period : -(-sinceAnchor / period);
        for (long day = Anchor.DayNumber + steps * period; day <= toInclusive.DayNumber; day += period)
            yield return DateOnly.FromDayNumber((int)day);
    }
}

/// <summary>
/// A given day of the month, every n months. A day past the end of a short month becomes that month's last day
/// (the 31st becomes the 30th, or the 28th or 29th in February). Yearly is n = 12 and six-monthly is n = 6.
/// </summary>
public sealed record MonthlyOnDay : SchedulePattern
{
    /// <summary>Creates the pattern.</summary>
    /// <param name="day">Day of the month, 1 to 31.</param>
    /// <param name="everyMonths">The gap in months, at least 1.</param>
    /// <param name="anchorMonth">Any month the schedule falls in. Required when <paramref name="everyMonths"/> is more than 1; ignored when it is 1.</param>
    /// <exception cref="ArgumentException">A parameter is out of range, or an anchor month is missing.</exception>
    public MonthlyOnDay(int day, int everyMonths = 1, YearMonth? anchorMonth = null)
    {
        RequireDay(day, nameof(day));
        AnchorMonth = RequireMonthCycle(everyMonths, anchorMonth);
        Day = day;
        EveryMonths = everyMonths;
    }

    /// <summary>Day of the month, 1 to 31, before clamping to the month's length.</summary>
    public int Day { get; }

    /// <summary>The gap between dates, in months.</summary>
    public int EveryMonths { get; }

    /// <summary>A month the schedule falls in, or null for a schedule that falls every month.</summary>
    public YearMonth? AnchorMonth { get; }

    /// <summary>12/n.</summary>
    public override Fraction OccurrencesPerYear => new(12, EveryMonths);

    internal override long LongestGapDays => 31L * EveryMonths + 7;

    internal override IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive)
    {
        foreach (var month in CycleMonths(fromInclusive, toInclusive, EveryMonths, AnchorMonth))
        {
            var date = ClampedDay(month, Day);
            if (date >= fromInclusive && date <= toInclusive) yield return date;
        }
    }
}

/// <summary>The last day of the month, every n months.</summary>
public sealed record MonthlyLastDay : SchedulePattern
{
    /// <summary>Creates the pattern.</summary>
    /// <param name="everyMonths">The gap in months, at least 1.</param>
    /// <param name="anchorMonth">Any month the schedule falls in. Required when <paramref name="everyMonths"/> is more than 1; ignored when it is 1.</param>
    /// <exception cref="ArgumentException">A parameter is out of range, or an anchor month is missing.</exception>
    public MonthlyLastDay(int everyMonths = 1, YearMonth? anchorMonth = null)
    {
        AnchorMonth = RequireMonthCycle(everyMonths, anchorMonth);
        EveryMonths = everyMonths;
    }

    /// <summary>The gap between dates, in months.</summary>
    public int EveryMonths { get; }

    /// <summary>A month the schedule falls in, or null for a schedule that falls every month.</summary>
    public YearMonth? AnchorMonth { get; }

    /// <summary>12/n.</summary>
    public override Fraction OccurrencesPerYear => new(12, EveryMonths);

    internal override long LongestGapDays => 31L * EveryMonths + 7;

    internal override IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive)
    {
        foreach (var month in CycleMonths(fromInclusive, toInclusive, EveryMonths, AnchorMonth))
        {
            var date = month.Last;
            if (date >= fromInclusive && date <= toInclusive) yield return date;
        }
    }
}

/// <summary>The first, second, third, fourth or last given weekday of the month, every n months. For example the last Friday.</summary>
public sealed record MonthlyNthWeekday : SchedulePattern
{
    /// <summary>Creates the pattern.</summary>
    /// <param name="week">Which occurrence of the weekday: first to fourth, or last.</param>
    /// <param name="weekday">The day of the week.</param>
    /// <param name="everyMonths">The gap in months, at least 1.</param>
    /// <param name="anchorMonth">Any month the schedule falls in. Required when <paramref name="everyMonths"/> is more than 1; ignored when it is 1.</param>
    /// <exception cref="ArgumentException">A parameter is out of range, or an anchor month is missing.</exception>
    public MonthlyNthWeekday(WeekOfMonth week, DayOfWeek weekday, int everyMonths = 1, YearMonth? anchorMonth = null)
    {
        if (week < WeekOfMonth.First || week > WeekOfMonth.Last)
            throw new ArgumentOutOfRangeException(nameof(week), week, "Week must be First to Fourth, or Last.");
        Weekdays.ValidateWeekday(weekday, nameof(weekday));
        AnchorMonth = RequireMonthCycle(everyMonths, anchorMonth);
        Week = week;
        Weekday = weekday;
        EveryMonths = everyMonths;
    }

    /// <summary>Which occurrence of the weekday in the month.</summary>
    public WeekOfMonth Week { get; }

    /// <summary>The day of the week.</summary>
    public DayOfWeek Weekday { get; }

    /// <summary>The gap between dates, in months.</summary>
    public int EveryMonths { get; }

    /// <summary>A month the schedule falls in, or null for a schedule that falls every month.</summary>
    public YearMonth? AnchorMonth { get; }

    /// <summary>12/n.</summary>
    public override Fraction OccurrencesPerYear => new(12, EveryMonths);

    internal override long LongestGapDays => 31L * EveryMonths + 7;

    internal override IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive)
    {
        foreach (var month in CycleMonths(fromInclusive, toInclusive, EveryMonths, AnchorMonth))
        {
            var date = DateIn(month);
            if (date >= fromInclusive && date <= toInclusive) yield return date;
        }
    }

    private DateOnly DateIn(YearMonth month)
    {
        if (Week == WeekOfMonth.Last)
        {
            var last = month.Last;
            return last.AddDays(-(((int)last.DayOfWeek - (int)Weekday + 7) % 7));
        }
        var first = month.First;
        return first.AddDays(((int)Weekday - (int)first.DayOfWeek + 7) % 7 + 7 * ((int)Week - 1));
    }
}

/// <summary>Two days every month, for example the 1st and the 15th. Each day clamps to the month's end like <see cref="MonthlyOnDay"/>.</summary>
public sealed record TwiceMonthly : SchedulePattern
{
    /// <summary>Creates the pattern. The two days may be given in either order but must differ.</summary>
    /// <exception cref="ArgumentException">A day is outside 1 to 31, or the two days are the same.</exception>
    public TwiceMonthly(int firstDay, int secondDay)
    {
        RequireDay(firstDay, nameof(firstDay));
        RequireDay(secondDay, nameof(secondDay));
        if (firstDay == secondDay) throw new ArgumentException("The two days must differ.", nameof(secondDay));
        FirstDay = Math.Min(firstDay, secondDay);
        SecondDay = Math.Max(firstDay, secondDay);
    }

    /// <summary>The earlier of the two days.</summary>
    public int FirstDay { get; }

    /// <summary>The later of the two days.</summary>
    public int SecondDay { get; }

    /// <summary>24.</summary>
    public override Fraction OccurrencesPerYear => new(24, 1);

    internal override long LongestGapDays => 31;

    internal override IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive)
    {
        foreach (var month in CycleMonths(fromInclusive, toInclusive, 1, null))
        {
            var a = ClampedDay(month, FirstDay);
            var b = ClampedDay(month, SecondDay);
            if (a >= fromInclusive && a <= toInclusive) yield return a;
            if (b != a && b >= fromInclusive && b <= toInclusive) yield return b;
        }
    }
}

/// <summary>
/// One date that does not repeat (SPEC 2.1, a need by a date that does not repeat, owner 6 December 2026). Its one base date
/// is the date. A one-off is stored and built with no offset and no weekend rule, so its occurrence is the date itself.
/// </summary>
public sealed record Once : SchedulePattern
{
    /// <summary>Creates the pattern.</summary>
    /// <param name="date">The one date.</param>
    public Once(DateOnly date) => Date = date;

    /// <summary>The one date.</summary>
    public DateOnly Date { get; }

    /// <summary>Zero: it does not happen every year (a one-off's Plan figure reads its cycle instead, SPEC 2.3).</summary>
    public override Fraction OccurrencesPerYear => new(0, 1);

    /// <summary>
    /// Zero: there is no second date, so no gap. <see cref="Schedule.PreviousBefore"/> then searches only the weekend
    /// allowance; its one caller passes the due date, before which nothing falls.
    /// </summary>
    internal override long LongestGapDays => 0;

    internal override IEnumerable<DateOnly> BaseDates(DateOnly fromInclusive, DateOnly toInclusive)
    {
        if (Date >= fromInclusive && Date <= toInclusive) yield return Date;
    }
}
