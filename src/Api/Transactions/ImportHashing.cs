using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Payees;

namespace Budgeting.Api.Transactions;

/// <summary>One split line as the hash sees it.</summary>
public sealed record ImportHashLine(Guid? CategoryId, long AmountCents, string Memo);

/// <summary>
/// The fields of a row that the import hash covers (SPEC 4.11): what a person can change about a row here. The payee
/// is its name (compared as <see cref="Payee.Normalise"/> does), so the hash does not depend on which payee row an
/// import created; split lines are compared as a set, so new line ids or a different save order do not matter.
/// </summary>
public sealed record ImportHashFields(
    DateOnly Date,
    long AmountCents,
    string? PayeeName,
    Guid? CategoryId,
    bool IsIncome,
    string Memo,
    TransactionState State,
    Guid? TransferAccountId,
    IReadOnlyCollection<ImportHashLine> Lines);

/// <summary>
/// The one function that hashes a row's own fields for <see cref="Transaction.ImportHash"/>. A row is "untouched
/// here" while its current fields hash to the stored value. Left out on purpose: the bill or pay link
/// (<c>OccurrenceMatcher</c> adds and moves it whenever anything is saved), the concurrency revision, approval,
/// ids the app generates (the row's, its split lines', the transfer pair's) and the creation time.
/// </summary>
public static class ImportHashing
{
    /// <summary>The length of a hash: SHA-256 as lower-case hex.</summary>
    public const int Length = 64;

    /// <summary>The hash of a stored row and its split lines. <paramref name="payeeName"/> is the name of the row's payee, or null.</summary>
    public static string Compute(Transaction row, string? payeeName, IEnumerable<Transaction> splitLines) =>
        Compute(new ImportHashFields(
            row.Date, row.AmountCents, payeeName, row.CategoryId, row.IsIncome, row.Memo, row.State, row.TransferAccountId,
            splitLines.Select(l => new ImportHashLine(l.CategoryId, l.AmountCents, l.Memo)).ToList()));

    public static string Compute(ImportHashFields fields)
    {
        var text = new StringBuilder();
        Append(text, fields.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Append(text, fields.AmountCents.ToString(CultureInfo.InvariantCulture));
        Append(text, Payee.Normalise(fields.PayeeName ?? ""));
        Append(text, Id(fields.CategoryId));
        Append(text, fields.IsIncome ? "1" : "0");
        Append(text, fields.Memo);
        Append(text, fields.State.ToString());
        Append(text, Id(fields.TransferAccountId));
        var lines = fields.Lines
            .Select(l => (Category: Id(l.CategoryId), l.AmountCents, l.Memo))
            .OrderBy(l => l.Category, StringComparer.Ordinal)
            .ThenBy(l => l.AmountCents)
            .ThenBy(l => l.Memo, StringComparer.Ordinal)
            .ToList();
        Append(text, lines.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var line in lines)
        {
            Append(text, line.Category);
            Append(text, line.AmountCents.ToString(CultureInfo.InvariantCulture));
            Append(text, line.Memo);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    private static string Id(Guid? id) => id?.ToString("N") ?? "";

    /// <summary>Each value is written with its length first, so no memo can make two different rows read the same.</summary>
    private static void Append(StringBuilder text, string value) =>
        text.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('|');
}
