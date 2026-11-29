using System.Diagnostics.CodeAnalysis;

namespace Budgeting.Engine;

/// <summary>
/// A calendar month: a year and a month number, with no day. This is the unit the budget works in.
/// The default value (year 0, month 0) is not a valid month; always construct one.
/// </summary>
public readonly record struct YearMonth : IComparable<YearMonth>
{
    /// <summary>Creates a month. Year must be 1 to 9999 and month 1 to 12.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The year or month is out of range.</exception>
    public YearMonth(int year, int month)
    {
        if (year < 1 || year > 9999) throw new ArgumentOutOfRangeException(nameof(year), year, "Year must be 1 to 9999.");
        if (month < 1 || month > 12) throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be 1 to 12.");
        Year = year;
        Month = month;
    }

    /// <summary>The year, 1 to 9999.</summary>
    public int Year { get; }

    /// <summary>The month number, 1 (January) to 12 (December).</summary>
    public int Month { get; }

    /// <summary>The month containing the given date.</summary>
    public static YearMonth From(DateOnly date) => new(date.Year, date.Month);

    /// <summary>The month for an integer key in the form yyyymm, for example 202612 for December 2026.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The key does not describe a valid month.</exception>
    public static YearMonth FromKey(int yyyymm)
    {
        if (yyyymm < 0) throw new ArgumentOutOfRangeException(nameof(yyyymm), yyyymm, "Month key must be yyyymm.");
        return new YearMonth(yyyymm / 100, yyyymm % 100);
    }

    /// <summary>This month as an integer key in the form yyyymm, for example 202612. Keys sort in month order.</summary>
    public int Key => Year * 100 + Month;

    /// <summary>The first day of the month.</summary>
    public DateOnly First => new(Year, Month, 1);

    /// <summary>The last day of the month.</summary>
    public DateOnly Last => new(Year, Month, DaysInMonth);

    /// <summary>The number of days in the month (28 to 31).</summary>
    public int DaysInMonth => DateTime.DaysInMonth(Year, Month);

    /// <summary>The following month.</summary>
    public YearMonth Next => AddMonths(1);

    /// <summary>The preceding month.</summary>
    public YearMonth Previous => AddMonths(-1);

    /// <summary>Moves forward (or back, for a negative count) by whole months.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The result falls outside years 1 to 9999.</exception>
    public YearMonth AddMonths(int months)
    {
        long index = MonthIndex + (long)months;
        if (index < 0 || index >= 9999L * 12) throw new ArgumentOutOfRangeException(nameof(months), months, "Result is outside years 1 to 9999.");
        return FromMonthIndex((int)index);
    }

    /// <summary>True if the date falls in this month.</summary>
    public bool Contains(DateOnly date) => date.Year == Year && date.Month == Month;

    /// <summary>How many times the given weekday falls in this month: always 4 or 5.</summary>
    public int CountOfWeekday(DayOfWeek weekday) => Scheduling.Weekdays.CountInRange(First, Last, weekday);

    /// <summary>The number of months from <paramref name="b"/> to <paramref name="a"/>; negative if a is earlier.</summary>
    public static int operator -(YearMonth a, YearMonth b) => a.MonthIndex - b.MonthIndex;

    /// <inheritdoc />
    public int CompareTo(YearMonth other) => MonthIndex.CompareTo(other.MonthIndex);

    /// <summary>True if <paramref name="a"/> is an earlier month than <paramref name="b"/>.</summary>
    public static bool operator <(YearMonth a, YearMonth b) => a.CompareTo(b) < 0;

    /// <summary>True if <paramref name="a"/> is a later month than <paramref name="b"/>.</summary>
    public static bool operator >(YearMonth a, YearMonth b) => a.CompareTo(b) > 0;

    /// <summary>True if <paramref name="a"/> is the same month as or earlier than <paramref name="b"/>.</summary>
    public static bool operator <=(YearMonth a, YearMonth b) => a.CompareTo(b) <= 0;

    /// <summary>True if <paramref name="a"/> is the same month as or later than <paramref name="b"/>.</summary>
    public static bool operator >=(YearMonth a, YearMonth b) => a.CompareTo(b) >= 0;

    /// <summary>The month as text in the form yyyy-MM, for example 2026-03.</summary>
    public override string ToString() =>
        Year.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + "-" +
        Month.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Reads a month written as yyyy-MM, for example 2026-03. Nothing else is accepted.</summary>
    /// <exception cref="FormatException">The text is not in that form or is not a valid month.</exception>
    public static YearMonth Parse(string text) =>
        TryParse(text, out var result) ? result : throw new FormatException($"'{text}' is not a month in the form yyyy-MM.");

    /// <summary>Reads a month written as yyyy-MM. Returns false, without throwing, for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out YearMonth result)
    {
        result = default;
        if (text is null || text.Length != 7 || text[4] != '-') return false;
        int year = 0, month = 0;
        for (int i = 0; i < 4; i++)
        {
            if (!char.IsAsciiDigit(text[i])) return false;
            year = year * 10 + (text[i] - '0');
        }
        for (int i = 5; i < 7; i++)
        {
            if (!char.IsAsciiDigit(text[i])) return false;
            month = month * 10 + (text[i] - '0');
        }
        if (year < 1 || month < 1 || month > 12) return false;
        result = new YearMonth(year, month);
        return true;
    }

    private int MonthIndex => (Year - 1) * 12 + (Month - 1);

    private static YearMonth FromMonthIndex(int index) => new(index / 12 + 1, index % 12 + 1);
}
