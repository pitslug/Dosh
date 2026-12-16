using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.FileImport;

/// <summary>How a value read: as it should, not at all, or as something the app cannot hold.</summary>
internal enum ValueRead { Ok, NotRead, OutOfBounds }

/// <summary>
/// Amounts and dates from a bank file, read by hand (docs/SPEC.md 4.31 "Reading a file"): never through floating point or
/// a culture's parser.
/// </summary>
internal static class BankFileValues
{
    /// <summary>
    /// An amount: digits with an optional sign, <c>$</c> and thousands commas, at most two decimals, or a figure in brackets
    /// for money out. <see cref="ValueRead.OutOfBounds"/> when it is a figure beyond <see cref="AmountBounds"/>. Empty text
    /// does not read.
    /// </summary>
    public static ValueRead Amount(string text, out long cents)
    {
        cents = 0;
        var s = text.Trim();
        var negative = false;
        if (s.Length >= 2 && s[0] == '(' && s[^1] == ')')
        {
            negative = true;
            s = s[1..^1].Trim();
            if (s.StartsWith('$')) s = s[1..];
        }
        else
        {
            var signed = false;
            if (s.Length > 0 && s[0] is '+' or '-') { negative = s[0] == '-'; signed = true; s = s[1..]; }
            if (s.StartsWith('$')) s = s[1..];
            if (!signed && s.Length > 0 && s[0] is '+' or '-') { negative = s[0] == '-'; s = s[1..]; }
        }

        var point = s.IndexOf('.');
        var whole = point < 0 ? s : s[..point];
        var fraction = point < 0 ? "" : s[(point + 1)..];
        if (point >= 0 && (fraction.Length < 1 || !AllDigits(fraction))) return ValueRead.NotRead;
        // More than two decimals read only when the extra ones are all zero ("-5.0000").
        if (fraction.Length > 2)
        {
            if (fraction[2..].Any(c => c != '0')) return ValueRead.NotRead;
            fraction = fraction[..2];
        }
        if (whole.Length == 0 && point < 0) return ValueRead.NotRead;
        if (!WholePart(whole)) return ValueRead.NotRead;

        // Worked out in whole dollars first, stopping once past the bound, so a long run of digits cannot overflow.
        long dollars = 0;
        const long beyondDollars = Import.ImportPlanner.MaxCents / 100 + 1;
        foreach (var c in whole)
        {
            if (c == ',') continue;
            dollars = dollars * 10 + (c - '0');
            if (dollars > beyondDollars) return ValueRead.OutOfBounds;
        }
        var fractionCents = fraction.Length switch { 0 => 0, 1 => (fraction[0] - '0') * 10, _ => (fraction[0] - '0') * 10 + (fraction[1] - '0') };
        var magnitude = dollars * 100 + fractionCents;
        var value = negative ? -magnitude : magnitude;
        if (!AmountBounds.Holds(value)) return ValueRead.OutOfBounds;
        cents = value;
        return ValueRead.Ok;
    }

    /// <summary>A date in the given order: day and month of one or two digits, a four-digit year, parts separated by
    /// <c>/</c>, <c>-</c> or <c>.</c> (one kind in a date). <see cref="ValueRead.OutOfBounds"/> outside <see cref="DateBounds"/>.</summary>
    public static ValueRead Date(string text, DateOrder order, out DateOnly date)
    {
        date = default;
        var s = text.Trim();
        var separator = s.IndexOfAny(new[] { '/', '-', '.' });
        if (separator < 0) return ValueRead.NotRead;
        var parts = s.Split(s[separator]);
        if (parts.Length != 3) return ValueRead.NotRead;
        var (y, m, d) = order switch
        {
            DateOrder.YearMonthDay => (parts[0], parts[1], parts[2]),
            DateOrder.MonthDayYear => (parts[2], parts[0], parts[1]),
            _ => (parts[2], parts[1], parts[0]),
        };
        if (y.Length != 4 || m.Length is < 1 or > 2 || d.Length is < 1 or > 2) return ValueRead.NotRead;
        if (!AllDigits(y) || !AllDigits(m) || !AllDigits(d)) return ValueRead.NotRead;
        return Make(int.Parse(y), int.Parse(m), int.Parse(d), out date);
    }

    /// <summary>An OFX date: its first eight characters are digits, <c>yyyyMMdd</c>; the rest (time, zone) is not read.</summary>
    public static ValueRead OfxDate(string text, out DateOnly date)
    {
        date = default;
        var s = text.Trim();
        if (s.Length < 8 || !AllDigits(s[..8])) return ValueRead.NotRead;
        return Make(int.Parse(s[..4]), int.Parse(s[4..6]), int.Parse(s[6..8]), out date);
    }

    private static ValueRead Make(int year, int month, int day, out DateOnly date)
    {
        date = default;
        if (month is < 1 or > 12 || day < 1) return ValueRead.NotRead;
        if (year < 1) return ValueRead.OutOfBounds;
        if (day > DateTime.DaysInMonth(year, month)) return ValueRead.NotRead;
        date = new DateOnly(year, month, day);
        return date < DateBounds.Min || date > DateBounds.Max ? ValueRead.OutOfBounds : ValueRead.Ok;
    }

    /// <summary>Digits, or digits in thousands groups: one to three, then groups of exactly three after each comma. May be
    /// empty (an amount such as <c>.50</c>).</summary>
    private static bool WholePart(string whole)
    {
        if (!whole.Contains(',')) return AllDigits(whole) || whole.Length == 0;
        var groups = whole.Split(',');
        if (groups[0].Length is < 1 or > 3 || !AllDigits(groups[0])) return false;
        for (var i = 1; i < groups.Length; i++)
        {
            if (groups[i].Length != 3 || !AllDigits(groups[i])) return false;
        }
        return true;
    }

    private static bool AllDigits(string s)
    {
        if (s.Length == 0) return false;
        foreach (var c in s)
        {
            if (c is < '0' or > '9') return false;
        }
        return true;
    }
}
