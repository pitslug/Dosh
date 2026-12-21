using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.FileImport;

/// <summary>
/// Reading CSV lines under chosen columns (docs/SPEC.md 4.31 "Columns"). Columns that cannot read a line are not a refusal:
/// the words name the first line that fails and what did not read.
/// </summary>
internal static class CsvRows
{
    public const string ChooseAmountWords = "Choose which column is the Amount, or which are Out and In.";
    public const string OneThingWords = "Each column can be chosen for one thing only.";
    public const string NoSuchColumnWords = "Each chosen column must be one of the file's columns.";
    public const string WidthWords = "A file can be read with 2 to 50 columns.";

    /// <summary>The most columns a file is read with.</summary>
    public const int MaxWidth = 50;

    /// <summary>Words for columns that could never read any file, or null.</summary>
    public static string? Problem(CsvColumns c)
    {
        if (c.Width is < 2 or > MaxWidth) return WidthWords;
        if ((c.Amount is not null) == (c.Out is not null || c.In is not null)) return ChooseAmountWords;
        var chosen = Chosen(c).ToList();
        if (chosen.Any(i => i < 0 || i >= c.Width)) return NoSuchColumnWords;
        if (chosen.Distinct().Count() != chosen.Count) return OneThingWords;
        return null;
    }

    /// <summary>The indexes of every chosen column.</summary>
    public static IEnumerable<int> Chosen(CsvColumns c)
    {
        yield return c.Date;
        if (c.Amount is { } amount) yield return amount;
        if (c.Out is { } @out) yield return @out;
        if (c.In is { } @in) yield return @in;
        yield return c.Description;
        if (c.Note is { } note) yield return note;
    }

    public static string OrderWords(DateOrder order) => order switch
    {
        DateOrder.YearMonthDay => "year-month-day",
        DateOrder.MonthDayYear => "month/day/year",
        _ => "day/month/year",
    };

    /// <summary>The rows the lines give under the columns (zero amounts counted, not returned), or the words for the first
    /// line that does not read. The columns have passed <see cref="Problem"/>. A line with fewer than the columns' width does
    /// not read.</summary>
    public static (List<BankFileRow> Rows, int ZeroSkipped, string? Problem) Read(IReadOnlyList<CsvLine> lines, CsvColumns c,
        bool descriptionLast)
    {
        var rows = new List<BankFileRow>(lines.Count);
        var zero = 0;
        var needed = c.Width;
        foreach (var line in lines)
        {
            var n = line.Number;
            var cells = line.Cells;
            if (cells.Count < needed) return Fail(cells.Count == 1 ? $"Line {n} has only 1 column." : $"Line {n} has only {cells.Count} columns.");
            // More cells than chosen are read only into an unquoted last description (a quoted one is its field).
            if (cells.Count > needed && !descriptionLast) return Fail($"Line {n} has {cells.Count} columns, more than the {needed} chosen.");
            // A line with more cells than the columns reads the rest into the description, unless what moved it along is an
            // amount written with a comma and no quotes ("1,234.56"), which would otherwise read as 1.00.
            if (line.Spilled && SplitAmountWords(n, cells, c) is { } split) return Fail(split);

            var dateText = cells[c.Date];
            if (string.IsNullOrWhiteSpace(dateText)) return Fail($"Line {n} has no date.");
            switch (BankFileValues.Date(dateText, c.DateOrder, out var date))
            {
                case ValueRead.NotRead: return Fail($"Line {n}: \"{BankFileText.Shown(dateText)}\" is not a date in {OrderWords(c.DateOrder)}.");
                case ValueRead.OutOfBounds: return Fail($"Line {n}: \"{BankFileText.Shown(dateText)}\" is before 1900 or after 2999.");
            }

            long cents;
            if (c.Amount is { } amountColumn)
            {
                var text = cells[amountColumn];
                if (string.IsNullOrWhiteSpace(text)) return Fail($"Line {n} has no amount.");
                if (AmountWords(n, text, out cents) is { } words) return Fail(words);
                if (c.ReverseAmounts) cents = -cents;
            }
            else
            {
                long? @out = null, @in = null;
                if (c.Out is { } outColumn && !string.IsNullOrWhiteSpace(cells[outColumn]))
                {
                    if (AmountWords(n, cells[outColumn], out var value) is { } words) return Fail(words);
                    @out = Math.Abs(value);
                }
                if (c.In is { } inColumn && !string.IsNullOrWhiteSpace(cells[inColumn]))
                {
                    if (AmountWords(n, cells[inColumn], out var value) is { } words) return Fail(words);
                    @in = Math.Abs(value);
                }
                if (@out is null && @in is null) return Fail($"Line {n} has no amount in Out or In.");
                if (@out is not 0 and not null && @in is not 0 and not null) return Fail($"Line {n} has an amount in both Out and In.");
                cents = (@in ?? 0) - (@out ?? 0);
            }
            if (cents == 0)
            {
                zero++;
                continue;
            }

            var payee = BankFileText.Stored(cells[c.Description], FieldLimits.Name);
            var memo = c.Note is { } noteColumn ? BankFileText.Stored(cells[noteColumn], FieldLimits.Memo) : "";
            rows.Add(new BankFileRow(n, date, cents, payee, memo.Length == 0 ? null : memo));
        }
        return (rows, zero, null);

        (List<BankFileRow>, int, string?) Fail(string words) => (new List<BankFileRow>(), 0, words);
    }

    /// <summary>
    /// The words for a line whose Amount, Out or In cell looks like the first part of an amount a comma split in two (one to
    /// three digits, the next cell starting with three digits), or null.
    /// </summary>
    private static string? SplitAmountWords(int line, IReadOnlyList<string> cells, CsvColumns c)
    {
        foreach (var column in new[] { c.Amount, c.Out, c.In })
        {
            if (column is not int at || at + 1 >= cells.Count) continue;
            var next = cells[at + 1];
            var comma = next.IndexOf(',');
            var rest = (comma < 0 ? next : next[..comma]).Trim();
            if (LeadingGroup.IsMatch(cells[at].Trim()) && TrailingGroup.IsMatch(rest))
                return $"Line {line}: \"{BankFileText.Shown(cells[at].Trim() + "," + rest)}\" looks like an amount with a comma in it, which splits it in two. Export the file with amounts in quotes, or without commas in them.";
        }
        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex LeadingGroup = new(@"^[-+(]?\$?\d{1,3}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex TrailingGroup = new(@"^\d{3}(\.\d*)?\)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Null when the text reads as an amount, otherwise the words saying why not.</summary>
    private static string? AmountWords(int line, string text, out long cents) =>
        BankFileValues.Amount(text, out cents) switch
        {
            ValueRead.Ok => null,
            ValueRead.OutOfBounds => AmountBounds.Beyond($"Line {line}: \"{BankFileText.Shown(text)}\""),
            _ => $"Line {line}: \"{BankFileText.Shown(text)}\" is not an amount.",
        };
}
