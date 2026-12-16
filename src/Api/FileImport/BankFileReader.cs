using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.FileImport;

/// <summary>
/// The pure reader of a bank's CSV or OFX export (docs/SPEC.md 4.31 "Reading a file" and "Columns"): no database, no HTTP,
/// no logging. Whatever bytes it is given it answers a read, or throws <see cref="ApiProblem"/> with a code from
/// <see cref="BankFileCodes"/>; nothing else.
/// </summary>
public static class BankFileReader
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxRows = 20_000;

    /// <summary>The cells of one of <see cref="BankFileRead.FirstLines"/> beyond this many are left out.</summary>
    internal const int MaxFirstLineCells = 50;

    internal const string GuessFailedWords = "The columns could not be worked out from this file. Choose which column is which.";

    /// <summary>
    /// Reads the whole file. columns null: guess them (CSV). Throws ApiProblem.BadInput(words, code) with a code from
    /// BankFileCodes for a file that cannot be imported at all; never throws anything else for any input bytes.
    /// </summary>
    public static BankFileRead Read(ReadOnlySpan<byte> file, CsvColumns? columns)
    {
        var text = BankFileText.Decode(file);
        return OfxReader.Looks(text) ? OfxReader.Read(text) : ReadCsv(text, columns);
    }

    internal static ApiProblem Unreadable() =>
        ApiProblem.BadInput("This file could not be read. Choose a CSV or OFX file exported from your bank.", BankFileCodes.Unreadable);

    internal static ApiProblem NoRows() => ApiProblem.BadInput("This file has no transactions.", BankFileCodes.NoRows);

    internal static ApiProblem TooLarge() =>
        ApiProblem.BadInput(FormattableString.Invariant($"This file has more than {MaxRows:N0} transactions. Export fewer days at a time."), BankFileCodes.TooLarge);

    internal static ApiProblem ManyAccounts() =>
        ApiProblem.BadInput("This file holds more than one account. Export one account at a time.", BankFileCodes.ManyAccounts);

    private static BankFileRead ReadCsv(string text, CsvColumns? given)
    {
        if (text.Contains('\0')) throw Unreadable();
        var lines = BankFileText.Lines(text);
        if (lines.Count == 0) throw NoRows();
        if (CsvLines.Split(lines[0].Text).Cells.Count < 2)
        {
            throw ApiProblem.BadInput(
                "This file could not be read: its first line has only one column. Choose a CSV or OFX file exported from your bank.",
                BankFileCodes.Unreadable);
        }
        if (lines.Count > MaxRows + 1) throw TooLarge();

        var firstLines = lines.Take(5)
            .Select(line => (IReadOnlyList<string>)CsvLines.Split(line.Text).Cells.Take(MaxFirstLineCells)
                .Select(cell => BankFileText.Stored(cell, FieldLimits.Name)).ToList())
            .ToList();

        if (given is not null) return Under(lines, given, guessed: false, firstLines);
        return Guessed(lines, firstLines);
    }

    /// <summary>The read under the columns: the rows, or the words for the first line that does not read.</summary>
    private static BankFileRead Under(List<(int Number, string Text)> lines, CsvColumns columns, bool guessed,
        IReadOnlyList<IReadOnlyList<string>> firstLines)
    {
        if (CsvRows.Problem(columns) is { } problem) return Problem(columns, guessed, problem, firstLines);
        var data = columns.HasHeadings ? lines.Skip(1).ToList() : lines;
        if (data.Count > MaxRows) throw TooLarge();
        if (data.Count == 0) throw NoRows();

        var fitted = CsvLines.Fit(data, columns.Width, restIntoLast: columns.Description == columns.Width - 1);
        var (rows, zero, words) = CsvRows.Read(fitted, columns, descriptionLast: columns.Description == columns.Width - 1);
        if (words is not null) return Problem(columns, guessed, words, firstLines);
        if (rows.Count == 0) throw NoRows();
        return new BankFileRead(BankFileFormat.Csv, rows, zero, columns, guessed, null, firstLines);
    }

    /// <summary>
    /// Guesses the columns, first taking every line as data, then the first as headings (headings when the first line's
    /// Date and Amount cells do not read but the following lines' do), and reads under the first guess that reads.
    /// </summary>
    private static BankFileRead Guessed(List<(int Number, string Text)> lines, IReadOnlyList<IReadOnlyList<string>> firstLines)
    {
        // Never more than the most columns a file is read with, so the guess's work is bounded whatever the file holds.
        var width = Math.Min(CsvLines.Width(lines), CsvRows.MaxWidth);
        var fitted = CsvLines.Fit(lines, width, restIntoLast: true);
        CsvGuess.Partial? best = null;
        foreach (var headings in new[] { false, true })
        {
            var data = headings ? fitted.Skip(1).ToList() : fitted;
            if (data.Count == 0) continue;
            var guess = CsvGuess.Guess(data, headings ? fitted[0] : null, width);
            if (guess.Complete)
            {
                if (guess.Columns(width) is { } guessed)
                {
                    var read = Under(lines, guessed, guessed: true, firstLines);
                    if (read.ColumnsProblem is null) return read;
                }
            }
            best ??= guess;
        }
        // A single line that reads under no guess is taken as headings with nothing under them.
        if (lines.Count == 1) throw NoRows();
        var columns = (best ?? CsvGuess.Partial.Nothing).Columns(width) ?? CsvGuess.Partial.Nothing.Columns(width);
        if (columns is null || best?.Date is null) return Problem(columns, true, GuessFailedWords, firstLines);
        // A date was found: the best guess's own words name the first line that does not read.
        var under = Under(lines, columns, guessed: true, firstLines);
        return under.ColumnsProblem is null ? under : Problem(columns, true, under.ColumnsProblem, firstLines);
    }

    private static BankFileRead Problem(CsvColumns? columns, bool guessed, string words, IReadOnlyList<IReadOnlyList<string>> firstLines) =>
        new(BankFileFormat.Csv, Array.Empty<BankFileRow>(), 0, columns, guessed, words, firstLines);
}
