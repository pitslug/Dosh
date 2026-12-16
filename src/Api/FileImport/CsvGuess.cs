namespace Budgeting.Api.FileImport;

/// <summary>
/// Guessing an account's first columns from the file (docs/SPEC.md 4.31 "Columns"): the column whose values all read as
/// dates (day/month/year unless a value proves another order); the one whose values all read as amounts, or two that are
/// never both filled (Out and In); the text column with the longest values; no Note. The caller bounds the width
/// (<see cref="CsvRows.MaxWidth"/>), and each cell is read once, so the work grows with the file and not with pairs of
/// cells.
/// </summary>
internal static class CsvGuess
{
    private static readonly DateOrder[] Orders = { DateOrder.DayMonthYear, DateOrder.YearMonthDay, DateOrder.MonthDayYear };
    private static readonly string[] OutWords = { "debit", "debits", "withdrawal", "withdrawals", "out", "spent", "payment", "payments" };
    private static readonly string[] InWords = { "credit", "credits", "deposit", "deposits", "in", "received" };

    /// <summary>What a cell holds, as far as amounts go.</summary>
    private enum Kind { Missing, Empty, Zero, Money, Other }

    /// <summary>
    /// What a guess found; any part may be missing. <see cref="AmountSure"/>: the amount (or Out and In) read on every line;
    /// otherwise <see cref="Amount"/> may be the column that read on most lines, a best guess to show.
    /// </summary>
    public sealed record Partial(bool HasHeadings, int? Date, DateOrder Order, int? Amount, int? Out, int? In, int? Description, bool AmountSure)
    {
        public static readonly Partial Nothing = new(false, null, DateOrder.DayMonthYear, null, null, null, null, false);

        public bool Complete => Date is not null && AmountSure && Description is not null;

        /// <summary>
        /// The columns, every part in a distinct column, so a best guess can be shown and chosen from: never failing
        /// <see cref="CsvRows.Problem"/>, or null when no such set exists. The width is the file's, widened to the parts a
        /// set needs (a date, an amount or Out and In, a description) within 2 to <see cref="CsvRows.MaxWidth"/>; a part
        /// with no free column left is dropped (In first, then Out), never assumed to fit.
        /// </summary>
        public CsvColumns? Columns(int fileWidth)
        {
            var parts = Out is not null && In is not null ? 4 : 3;
            var width = Math.Clamp(Math.Max(fileWidth, parts), 2, CsvRows.MaxWidth);
            var used = new HashSet<int>();
            int? Take(int? found)
            {
                int? column = found is { } f && f >= 0 && f < width && !used.Contains(f) ? f : null;
                for (var i = 0; column is null && i < width; i++)
                {
                    if (!used.Contains(i)) column = i;
                }
                if (column is { } taken) used.Add(taken);
                return column;
            }

            if (Take(Date) is not { } date) return null;
            int? amount = null, @out = null, @in = null;
            if (Out is not null) @out = Take(Out);
            if (In is not null) @in = Take(In);
            // The description keeps its own column before a filled-in amount takes the next free one.
            int? description = Description is { } d && d >= 0 && d < width && !used.Contains(d) ? d : null;
            if (description is { } kept) used.Add(kept);
            if (@out is null && @in is null) amount = Take(Amount);
            description ??= Take(null);
            if (description is null && @in is { } freedIn)
            {
                used.Remove(freedIn);
                @in = null;
                description = Take(null);
            }
            if (description is null && @out is { } freedOut && @in is not null)
            {
                used.Remove(freedOut);
                @out = null;
                description = Take(null);
            }
            if (description is null || (amount is null && @out is null && @in is null)) return null;
            var columns = new CsvColumns(HasHeadings, date, amount, @out, @in, description.Value, null, Order, false, width);
            return CsvRows.Problem(columns) is null ? columns : null;
        }
    }

    /// <summary>The guess for the data lines (every line after the heading, when <paramref name="heading"/> is given).</summary>
    public static Partial Guess(IReadOnlyList<CsvLine> data, CsvLine? heading, int width)
    {
        string? Cell(CsvLine line, int column) => column < line.Cells.Count ? line.Cells[column] : null;
        HashSet<string> HeadingOf(int column) => heading is null ? new HashSet<string>() : Words((Cell(heading, column) ?? "").ToLowerInvariant());

        int? date = null;
        var order = DateOrder.DayMonthYear;
        for (var column = 0; column < width && date is null; column++)
        {
            foreach (var candidate in Orders)
            {
                if (data.All(line => Cell(line, column) is { } text && BankFileValues.Date(text, candidate, out _) == ValueRead.Ok))
                {
                    date = column;
                    order = candidate;
                    break;
                }
            }
        }

        // Each cell read once.
        var kinds = new Kind[width][];
        var marked = new bool[width];
        var lengths = new long[width];
        for (var column = 0; column < width; column++)
        {
            kinds[column] = new Kind[data.Count];
            for (var row = 0; row < data.Count; row++)
            {
                var cell = Cell(data[row], column);
                kinds[column][row] = KindOf(cell, out var isMarked);
                marked[column] |= isMarked;
                lengths[column] += cell?.Trim().Length ?? 0;
            }
        }
        bool All(int column, Func<Kind, bool> test) => kinds[column].All(test);
        static bool IsFigure(Kind k) => k is Kind.Zero or Kind.Money;

        var free = Enumerable.Range(0, width).Where(c => c != date && !HeadingOf(c).Contains("balance")).ToList();
        // A column of figures or blanks; only these can be an amount, or Out or In.
        var figures = free.Where(c => All(c, k => IsFigure(k) || k == Kind.Empty)).ToList();
        var singles = figures.Where(c => All(c, IsFigure)).ToList();
        // A column whose figures carry a decimal point or a sign before one that might be a reference number.
        int? single = singles.Where(c => marked[c]).Cast<int?>().FirstOrDefault() ?? singles.Cast<int?>().FirstOrDefault();

        (int First, int Second)? pair = null;
        for (var a = 0; a < figures.Count && pair is null; a++)
        {
            for (var b = a + 1; b < figures.Count; b++)
            {
                var (i, j) = (figures[a], figures[b]);
                var fits = true;
                for (var row = 0; row < data.Count && fits; row++)
                {
                    // A zero counts as not filled; a line needs something in one of the two.
                    var x = kinds[i][row];
                    var y = kinds[j][row];
                    fits = !(x == Kind.Money && y == Kind.Money) && !(x == Kind.Empty && y == Kind.Empty);
                }
                if (fits && kinds[i].Contains(Kind.Money) && kinds[j].Contains(Kind.Money))
                {
                    pair = (i, j);
                    break;
                }
            }
        }

        int? amount = null, @out = null, @in = null;
        var sure = true;
        if (pair is (int first, int second))
        {
            var a = HeadingOf(first);
            var b = HeadingOf(second);
            var named = a.Overlaps(OutWords) || a.Overlaps(InWords) || b.Overlaps(OutWords) || b.Overlaps(InWords);
            if (single is { } s && !named && s < first) amount = s;
            else
            {
                var firstIsIn = (a.Overlaps(InWords) && !a.Overlaps(OutWords)) || (!a.Overlaps(OutWords) && b.Overlaps(OutWords) && !b.Overlaps(InWords));
                (@out, @in) = firstIsIn ? (second, first) : (first, second);
            }
        }
        else if (single is { } s) amount = s;
        else
        {
            // Nothing read on every line: the column with the most figures, as a best guess to show.
            sure = false;
            amount = free.Where(c => kinds[c].Contains(Kind.Money))
                .OrderByDescending(c => kinds[c].Count(k => k == Kind.Money)).ThenBy(c => c).Cast<int?>().FirstOrDefault();
        }

        var rest = free.Where(c => c != amount && c != @out && c != @in).ToList();
        var text = rest.Where(c => !All(c, k => IsFigure(k) || k == Kind.Empty)).ToList();
        int? description = (text.Count > 0 ? text : rest)
            .OrderByDescending(c => lengths[c]).ThenBy(c => c)
            .Cast<int?>().FirstOrDefault();

        return new Partial(heading is not null, date, order, amount, @out, @in, description, sure);
    }

    private static Kind KindOf(string? text, out bool marked)
    {
        marked = false;
        if (text is null) return Kind.Missing;
        if (string.IsNullOrWhiteSpace(text)) return Kind.Empty;
        if (BankFileValues.Amount(text, out var cents) != ValueRead.Ok) return Kind.Other;
        marked = text.AsSpan().IndexOfAny(".-+(") >= 0;
        return cents == 0 ? Kind.Zero : Kind.Money;
    }

    private static HashSet<string> Words(string heading)
    {
        var words = new HashSet<string>();
        var start = 0;
        for (var i = 0; i <= heading.Length; i++)
        {
            if (i < heading.Length && char.IsLetter(heading[i])) continue;
            if (i > start) words.Add(heading[start..i]);
            start = i + 1;
        }
        return words;
    }
}
