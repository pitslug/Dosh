using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.FileImport;

/// <summary>What becomes of one row of a bank file (docs/SPEC.md 4.31, "Which rows are new").</summary>
public enum FileRowFate { New, AlreadyHere, DeletedEarlier, SkippedFeed }

public sealed record PlannedFileRow(BankFileRow Row, string ImportId, FileRowFate Fate);

/// <summary>
/// The file's rows by what becomes of them. <see cref="Rows"/> is every transaction of the file and <see cref="SkippedZero"/> the
/// rows whose amount was zero, so <see cref="Rows"/> = <see cref="New"/> + <see cref="AlreadyHere"/> + <see cref="DeletedEarlier"/> +
/// <see cref="SkippedZero"/> + <see cref="SkippedFeed"/>.
/// </summary>
public sealed record FileImportCounts(int Rows, int New, int AlreadyHere, int DeletedEarlier, int SkippedZero, int SkippedFeed);

/// <summary>One row deleted earlier, as the preview lists it.</summary>
public sealed record DeletedFileRow(DateOnly Date, string PayeeText, long AmountCents);

public sealed record FileImportPlan(
    IReadOnlyList<PlannedFileRow> Rows,
    FileImportCounts Counts,
    DateOnly? FirstDate,
    DateOnly? LastDate,
    DateOnly? FeedThrough,
    IReadOnlyList<DeletedFileRow> Deleted,
    string? PlanHash);

/// <summary>
/// Plans a bank file's import into one account (docs/SPEC.md 4.31): pure, from what the reader made of the file and what the account
/// holds. Each row is named by <see cref="FileRows.ImportIdFor"/>, its occurrence counted among the file's rows with its date and
/// amount in file order. A row dated on or before the linked account's bank feed's newest posted date is skipped, deleted or not;
/// otherwise one whose import id is stored is already here, one held only in a tombstone was deleted earlier, and the rest are new.
/// </summary>
public static class FileImportPlanner
{
    /// <summary>The most rows deleted earlier the preview lists; all are counted.</summary>
    public const int MaxDeletedListed = 500;

    /// <param name="stored">The <c>file:</c> import ids of the account's transactions.</param>
    /// <param name="tombstoned">The <c>file:</c> import ids of the account's tombstones.</param>
    /// <param name="newestPosted">The linked account's <c>BankLink.NewestPostedDate</c>, or null (not linked, or nothing pulled yet).</param>
    public static FileImportPlan Plan(Guid accountId, BankFileRead read, IReadOnlySet<string> stored, IReadOnlySet<string> tombstoned, DateOnly? newestPosted)
    {
        var seen = new Dictionary<(DateOnly, long), int>();
        var rows = new List<PlannedFileRow>(read.Rows.Count);
        foreach (var row in read.Rows)
        {
            var occurrence = seen[(row.Date, row.AmountCents)] = seen.GetValueOrDefault((row.Date, row.AmountCents)) + 1;
            var importId = FileRows.ImportIdFor(accountId, row.Date, row.AmountCents, occurrence);
            var fate = newestPosted is { } through && row.Date <= through ? FileRowFate.SkippedFeed
                : stored.Contains(importId) ? FileRowFate.AlreadyHere
                : tombstoned.Contains(importId) ? FileRowFate.DeletedEarlier
                : FileRowFate.New;
            rows.Add(new PlannedFileRow(row, importId, fate));
        }

        int Count(FileRowFate fate) => rows.Count(r => r.Fate == fate);
        var counts = new FileImportCounts(rows.Count + read.ZeroSkipped, Count(FileRowFate.New), Count(FileRowFate.AlreadyHere),
            Count(FileRowFate.DeletedEarlier), read.ZeroSkipped, Count(FileRowFate.SkippedFeed));
        var deleted = rows.Where(r => r.Fate == FileRowFate.DeletedEarlier).Take(MaxDeletedListed)
            .Select(r => new DeletedFileRow(r.Row.Date, r.Row.PayeeText, r.Row.AmountCents)).ToList();
        return new FileImportPlan(
            rows,
            counts,
            rows.Count == 0 ? null : rows.Min(r => r.Row.Date),
            rows.Count == 0 ? null : rows.Max(r => r.Row.Date),
            counts.SkippedFeed > 0 ? newestPosted : null,
            deleted,
            read.ColumnsProblem is null ? Hash(accountId, rows, read.Columns) : null);
    }

    /// <summary>
    /// SHA-256 (base64url) over the account, each new and each deleted-earlier row's import id and amount in file order, and the
    /// columns: what the import would write. Every input is stored or derived from the file; nothing minted for the request.
    /// </summary>
    private static string Hash(Guid accountId, IEnumerable<PlannedFileRow> rows, CsvColumns? columns)
    {
        var text = new StringBuilder();
        text.Append("account ").Append(accountId.ToString("D")).Append('\n');
        text.Append("columns ").Append(columns is null ? "-" : ColumnsText(columns)).Append('\n');
        foreach (var row in rows)
        {
            var kind = row.Fate switch { FileRowFate.New => "new", FileRowFate.DeletedEarlier => "deleted", _ => null };
            if (kind is null) continue;
            text.Append(kind).Append(' ').Append(row.ImportId).Append(' ').Append(row.Row.AmountCents.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        return WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string ColumnsText(CsvColumns c) => string.Join(' ',
        c.HasHeadings, c.Date, Text(c.Amount), Text(c.Out), Text(c.In), c.Description, Text(c.Note), c.DateOrder, c.ReverseAmounts, c.Width);

    private static string Text(int? column) => column?.ToString(CultureInfo.InvariantCulture) ?? "-";
}
