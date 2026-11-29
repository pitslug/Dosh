namespace Budgeting.Engine.Scheduling;

/// <summary>Counting and locating weekdays. Weeks run Monday to Sunday.</summary>
public static class Weekdays
{
    /// <summary>
    /// How many times the weekday falls in the calendar month: always 4 or 5. This is the number of
    /// weeks a weekly need is multiplied by for that month.
    /// </summary>
    public static int CountInMonth(YearMonth month, DayOfWeek weekday) => CountInRange(month.First, month.Last, weekday);

    /// <summary>How many times the weekday falls between the two dates, both included.</summary>
    /// <exception cref="ArgumentException">The range ends before it starts, or the weekday is not a real day.</exception>
    public static int CountInRange(DateOnly fromInclusive, DateOnly toInclusive, DayOfWeek weekday)
    {
        if (toInclusive < fromInclusive) throw new ArgumentException("The range ends before it starts.", nameof(toInclusive));
        ValidateWeekday(weekday, nameof(weekday));
        int days = toInclusive.DayNumber - fromInclusive.DayNumber + 1;
        int firstOffset = ((int)weekday - (int)fromInclusive.DayOfWeek + 7) % 7;
        return days / 7 + (firstOffset < days % 7 ? 1 : 0);
    }

    /// <summary>The Monday on or before the date: the start of its Monday-to-Sunday week.</summary>
    public static DateOnly MondayOf(DateOnly date)
    {
        int sinceMonday = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-sinceMonday);
    }

    internal static void ValidateWeekday(DayOfWeek weekday, string paramName)
    {
        if (weekday < DayOfWeek.Sunday || weekday > DayOfWeek.Saturday)
            throw new ArgumentOutOfRangeException(paramName, weekday, "Not a day of the week.");
    }
}
