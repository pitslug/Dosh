using Budgeting.Api.FileImport;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// What makes a row a bank row (docs/SPEC.md 4.19): its import id came from the bank, through the bank feed (<c>bank-feed:</c>,
/// <see cref="FeedRows.ImportIdPrefix"/>) or a bank file (<c>file:</c>, <see cref="FileRows.ImportIdPrefix"/>, 4.31). The one rule:
/// Merge, Unmatch, matching on arrival, keeping the bank's leg (4.24), marking it not cleared (4.20), a payee rule made by an edit
/// and HTTP ingest's refusal all ask it. A question about the feed alone (a pull's newest posted date) reads
/// <see cref="FeedRows.ImportIdPrefix"/> itself.
/// </summary>
public static class BankRows
{
    /// <summary>Whether an import id is one only the bank feed or a bank file writes.</summary>
    public static bool IsBankImportId(string? importId) =>
        importId is not null
        && (importId.StartsWith(FeedRows.ImportIdPrefix, StringComparison.Ordinal) || importId.StartsWith(FileRows.ImportIdPrefix, StringComparison.Ordinal));

    /// <summary>The rows whose import id is a bank row's (<see cref="IsBankImportId"/>), in SQL.</summary>
    public static IQueryable<Transaction> WithBankImportId(this IQueryable<Transaction> rows) =>
        rows.Where(t => t.ImportId != null && (t.ImportId.StartsWith(FeedRows.ImportIdPrefix) || t.ImportId.StartsWith(FileRows.ImportIdPrefix)));

    /// <summary>The tombstones of bank rows (<see cref="IsBankImportId"/>), in SQL.</summary>
    public static IQueryable<ImportTombstone> WithBankImportId(this IQueryable<ImportTombstone> tombstones) =>
        tombstones.Where(t => t.ImportId.StartsWith(FeedRows.ImportIdPrefix) || t.ImportId.StartsWith(FileRows.ImportIdPrefix));
}
