namespace Budgeting.Api.FileImport;

/// <summary>What a bank export file turned out to be, judged from its bytes (docs/SPEC.md 4.31 "Reading a file").</summary>
public enum BankFileFormat { Csv, Ofx }

/// <summary>The order of a CSV date's parts: day/month/year, year-month-day or month/day/year.</summary>
public enum DateOrder { DayMonthYear, YearMonthDay, MonthDayYear }

/// <summary>
/// Which CSV columns hold what (docs/SPEC.md 4.31 "Columns"). Column indexes are 0-based. Exactly one of Amount, or Out
/// and/or In (at least one of the two), is set. Width: the number of columns the person confirmed (the guess sets it to the
/// file's narrowest line, at most 50); 2 to 50, every chosen index below it. When Description == Width - 1 and its cell is
/// not quoted, a line with more cells than Width puts the rest of the line, as written, into Description; a line with fewer
/// than Width cells does not read. ReverseAmounts applies only to a single Amount column; Out and In give in minus out.
/// </summary>
public sealed record CsvColumns(bool HasHeadings, int Date, int? Amount, int? Out, int? In, int Description, int? Note,
    DateOrder DateOrder, bool ReverseAmounts, int Width);

/// <summary>
/// One transaction as the file gives it. Line: the 1-based line of the file (CSV) or the 1-based place of the STMTTRN (OFX),
/// used only in words. PayeeText and Memo are cleaned with FeedRows.Clean and cut to FieldLimits.Name and FieldLimits.Memo.
/// PayeeText may be empty. AmountCents is never zero (zero rows are counted, not returned) and is within AmountBounds.
/// </summary>
public sealed record BankFileRow(int Line, DateOnly Date, long AmountCents, string PayeeText, string? Memo);

/// <summary>Everything the reader took from one file (docs/SPEC.md 4.31).</summary>
public sealed record BankFileRead(
    BankFileFormat Format,
    IReadOnlyList<BankFileRow> Rows,                     // in file order; empty when ColumnsProblem is set
    int ZeroSkipped,
    CsvColumns? Columns,                                 // CSV: the columns used (given or guessed); OFX: null
    bool ColumnsGuessed,                                 // CSV: true when no columns were given
    string? ColumnsProblem,                              // CSV only: plain words naming the first line that fails and what did not read
    IReadOnlyList<IReadOnlyList<string>> FirstLines);    // CSV: the first five non-blank lines split into cells, each cleaned; OFX: empty

/// <summary>The codes of a bank file import's refusals (docs/SPEC.md 4.31 "Preview and import"), part of the API contract.</summary>
public static class BankFileCodes
{
    public const string TooLarge = "file_too_large";          // reader: more than MaxRows transactions. F2: more than MaxBytes.
    public const string Unreadable = "file_unreadable";
    public const string NoRows = "file_no_rows";
    public const string Currency = "file_currency";
    public const string ManyAccounts = "file_many_accounts";
    public const string AccountKind = "file_account_kind";    // used by F2 only
    public const string Changed = "file_import_changed";      // used by F2 only
}
