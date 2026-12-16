namespace Budgeting.Api.FileImport;

/// <summary>
/// Guessing an account's first columns from the file (docs/SPEC.md 4.31 "Columns"): the column whose values all read as
/// dates (day/month/year unless a value proves another order); the one whose values all read as amounts, or two that are
/// never both filled (Out and In); the text column with the longest values; no Note.
/// </summary>
internal static class CsvGuess
{
    private static readonly DateOrder[] Orders = { DateOrder.DayMonthYear, DateOrder.YearMonthDay, DateOrder.MonthDayYear };
    private static readonly string[] OutWords = { "debit", "debits", "withdrawal", "withdrawals", "out", "spent", "payment", "payments" };
    private static readonly string[] InWords = { "credit", "credits", "deposit", "deposits", "in", "received" };

    /// <summary>What a guess found; any part may be missing.</summary>
    public sealed record Partial(bool HasHeadings, int? Date, DateOrder Order, int? Amount, int? Out, int? In, int? Description)
    {
        public bool Complete => Date is not null && (Amount is not null || Out is not null || In is not null) && Description is not null;

        public CsvColumns Columns(int width)
        {
            var date = Date ?? 0;
            int? amount = Amount, @out = Out, @in = In;
            if (amount is null && @out is null && @in is null) amount = date == 0 ? 1 : 0;
            var used = new[] { date, amount, @out, @in }.Where(i => i is not null).Select(i => i!.Value).ToHashSet();
            var description = Description
                ?? Enumerable.Range(0, Math.Max(width, 0)).Where(i => !used.Contains(i)).Select(i => (int?)i).FirstOrDefault()
                ?? Math.Max(width - 1, 0);
            return new CsvColumns(HasHeadings, date, amount, @out, @in, description, null, Order, false);
        }
    }

    /// <summary>The guess for the data lines (every line after the heading, when <paramref name="heading"/> is given).</summary>
    public static Partial Guess(IReadOnlyList<CsvLine> data, CsvLine? heading, int width)
    {
        string? Cell(CsvLine line, int column) => column < line.Cells.Count ? line.Cells[column] : null;
        string HeadingOf(int column) => heading is null ? "" : (Cell(heading, column) ?? "").ToLowerInvariant();
        bool IsBalance(int column) => Words(HeadingOf(column)).Contains("balance");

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

        bool IsAmount(string? text) => text is not null && BankFileValues.Amount(text, out _) == ValueRead.Ok;
        bool IsEmpty(string? text) => text is not null && string.IsNullOrWhiteSpace(text);
        var free = Enumerable.Range(0, width).Where(c => c != date && !IsBalance(c)).ToList();

        int? single = free.Cast<int?>().FirstOrDefault(c => data.All(line => IsAmount(Cell(line, c!.Value))));
        (int, int)? pair = null;
        foreach (var i in free)
        {
            foreach (var j in free.Where(j => j > i))
            {
                var fits = data.All(line =>
                {
                    var a = Cell(line, i);
                    var b = Cell(line, j);
                    var aFilled = IsAmount(a);
                    var bFilled = IsAmount(b);
                    return (aFilled || IsEmpty(a)) && (bFilled || IsEmpty(b)) && aFilled != bFilled;
                });
                if (fits && data.Any(line => !IsEmpty(Cell(line, i))) && data.Any(line => !IsEmpty(Cell(line, j))))
                {
                    pair = (i, j);
                    break;
                }
            }
            if (pair is not null) break;
        }

        int? amount = null, @out = null, @in = null;
        if (single is { } s && (pair is null || s < pair.Value.Item1)) amount = s;
        else if (pair is (int first, int second))
        {
            var a = Words(HeadingOf(first));
            var b = Words(HeadingOf(second));
            bool Names(HashSet<string> words, string[] list) => words.Overlaps(list);
            var firstIsIn = (Names(a, InWords) && !Names(a, OutWords)) || (!Names(a, OutWords) && Names(b, OutWords) && !Names(b, InWords));
            (@out, @in) = firstIsIn ? (second, first) : (first, second);
        }

        var rest = free.Where(c => c != amount && c != @out && c != @in).ToList();
        var text = rest.Where(c => !data.All(line => IsAmount(Cell(line, c)))).ToList();
        int? description = (text.Count > 0 ? text : rest)
            .Select(c => (Column: (int?)c, Length: data.Sum(line => (long)(Cell(line, c)?.Trim().Length ?? 0))))
            .OrderByDescending(x => x.Length).ThenBy(x => x.Column)
            .Select(x => x.Column).FirstOrDefault();

        return new Partial(heading is not null, date, order, amount, @out, @in, description);
    }

    private static HashSet<string> Words(string heading) =>
        heading.SplitWhere(c => !char.IsLetter(c)).Where(w => w.Length > 0).ToHashSet();

    private static string[] SplitWhere(this string text, Func<char, bool> isSeparator)
    {
        var words = new List<string>();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !isSeparator(text[i])) continue;
            words.Add(text[start..i]);
            start = i + 1;
        }
        return words.ToArray();
    }
}
