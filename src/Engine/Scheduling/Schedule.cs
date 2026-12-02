namespace Budgeting.Engine.Scheduling;

/// <summary>
/// When something recurs: a base pattern, then an offset in days, then an optional weekend rule, applied in that order.
/// For example "the Wednesday after the last Friday of the month" is the last-Friday pattern with an offset of 5 days.
/// Used by bills and pays alike.
/// </summary>
public sealed record Schedule
{
    /// <summary>Creates a schedule.</summary>
    /// <param name="pattern">The base pattern.</param>
    /// <param name="offsetDays">Days added to every base date; may be negative. Default 0.</param>
    /// <param name="weekendRule">What to do when the offset date is a Saturday or Sunday. Default none.</param>
    /// <exception cref="ArgumentException">The pattern is missing or the weekend rule is not a defined value.</exception>
    public Schedule(SchedulePattern pattern, int offsetDays = 0, WeekendRule weekendRule = WeekendRule.None)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (weekendRule is not (WeekendRule.None or WeekendRule.PreviousWeekday or WeekendRule.NextWeekday))
            throw new ArgumentOutOfRangeException(nameof(weekendRule), weekendRule, "Unknown weekend rule.");
        Pattern = pattern;
        OffsetDays = offsetDays;
        WeekendRule = weekendRule;
    }

    /// <summary>The base pattern.</summary>
    public SchedulePattern Pattern { get; }

    /// <summary>Days added to every base date before the weekend rule. May be negative.</summary>
    public int OffsetDays { get; }

    /// <summary>What happens to a date that lands on a weekend after the offset.</summary>
    public WeekendRule WeekendRule { get; }

    /// <summary>How many times a year this falls, exactly: 52/n for every n weeks, 12/n for the monthly kinds, 24 for twice monthly.</summary>
    public Fraction OccurrencesPerYear => Pattern.OccurrencesPerYear;

    /// <summary>
    /// Every date the schedule falls on between the two dates, both included, in ascending order with no duplicates.
    /// Dates moved into the window by the offset or weekend rule are included, and dates moved out of it are not.
    /// The sequence is lazy, so an open-ended window (up to <see cref="DateOnly.MaxValue"/>) is fine with Take or First.
    /// </summary>
    /// <exception cref="ArgumentException">The window ends before it starts.</exception>
    public IEnumerable<DateOnly> Occurrences(DateOnly fromInclusive, DateOnly toInclusive)
    {
        if (toInclusive < fromInclusive) throw new ArgumentException("The window ends before it starts.", nameof(toInclusive));
        return OccurrencesIterator(fromInclusive, toInclusive);
    }

    /// <summary>The first date the schedule falls on that is on or after the given date, or null if there is none before the end of the calendar.</summary>
    public DateOnly? NextOnOrAfter(DateOnly date)
    {
        foreach (var d in OccurrencesIterator(date, DateOnly.MaxValue)) return d;
        return null;
    }

    /// <summary>
    /// The latest date the schedule falls on strictly before the given date, or null when none falls in the longest
    /// gap the pattern allows (SPEC 2.1). The window is worked out in 64-bit and cut off at the earliest date, so a
    /// stored gap far beyond today's bounds still answers and never throws.
    /// </summary>
    public DateOnly? PreviousBefore(DateOnly date)
    {
        if (date == DateOnly.MinValue) return null;
        long low = Math.Max(DateOnly.MinValue.DayNumber, date.DayNumber - (Pattern.LongestGapDays + WeekendAllowance));
        DateOnly? latest = null;
        foreach (var d in OccurrencesIterator(DateOnly.FromDayNumber((int)low), date.AddDays(-1))) latest = d;
        return latest;
    }

    /// <summary>
    /// The pattern's own date of an occurrence, before the offset and the weekend rule moved it (a month-end clamp is part
    /// of the pattern), or null when the schedule does not fall on the date. Where the weekend rule merged two base dates
    /// into one occurrence, the earlier. Worked out in 64-bit and cut off at the calendar's ends, so it never throws.
    /// </summary>
    public DateOnly? BaseOf(DateOnly occurrence)
    {
        long low = Math.Max(DateOnly.MinValue.DayNumber, (long)occurrence.DayNumber - OffsetDays - MaxWeekendShift);
        long high = Math.Min(DateOnly.MaxValue.DayNumber, (long)occurrence.DayNumber - OffsetDays + MaxWeekendShift);
        if (low > high) return null;
        foreach (var baseDate in Pattern.BaseDates(DateOnly.FromDayNumber((int)low), DateOnly.FromDayNumber((int)high)))
            if (Adjust(baseDate.DayNumber + (long)OffsetDays) == occurrence.DayNumber) return baseDate;
        return null;
    }

    // The weekend rule can stretch a gap by up to two days; three is the margin SPEC 2.1 states.
    private const long WeekendAllowance = 3;

    /// <summary>The first date the schedule falls on that is strictly after the given date, or null if there is none.</summary>
    public DateOnly? NextAfter(DateOnly date) => date == DateOnly.MaxValue ? null : NextOnOrAfter(date.AddDays(1));

    // The weekend rule moves a date by at most two days either way.
    private const int MaxWeekendShift = 2;

    private IEnumerable<DateOnly> OccurrencesIterator(DateOnly fromInclusive, DateOnly toInclusive)
    {
        // Any base date whose final date lands in the window lies in this wider window.
        long low = Math.Max(DateOnly.MinValue.DayNumber, (long)fromInclusive.DayNumber - OffsetDays - MaxWeekendShift);
        long high = Math.Min(DateOnly.MaxValue.DayNumber, (long)toInclusive.DayNumber - OffsetDays + MaxWeekendShift);
        if (low > high) yield break;

        // Offset then weekend rule never reorders dates (it can only merge neighbours), so the output stays
        // ascending and duplicates can only be adjacent.
        DateOnly? previous = null;
        foreach (var baseDate in Pattern.BaseDates(DateOnly.FromDayNumber((int)low), DateOnly.FromDayNumber((int)high)))
        {
            long day = Adjust(baseDate.DayNumber + (long)OffsetDays);
            if (day < fromInclusive.DayNumber) continue;
            if (day > toInclusive.DayNumber) yield break;
            var date = DateOnly.FromDayNumber((int)day);
            if (date == previous) continue;
            previous = date;
            yield return date;
        }
    }

    private long Adjust(long dayNumber)
    {
        if (WeekendRule == WeekendRule.None) return dayNumber;
        // DayNumber 0 (1 January 0001) is a Monday, so (dayNumber mod 7) is 5 for Saturday and 6 for Sunday.
        long dow = ((dayNumber % 7) + 7) % 7;
        return (WeekendRule, dow) switch
        {
            (WeekendRule.PreviousWeekday, 5) => dayNumber - 1,
            (WeekendRule.PreviousWeekday, 6) => dayNumber - 2,
            (WeekendRule.NextWeekday, 5) => dayNumber + 2,
            (WeekendRule.NextWeekday, 6) => dayNumber + 1,
            _ => dayNumber,
        };
    }
}
