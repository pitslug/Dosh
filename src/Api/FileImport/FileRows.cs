using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.FileImport;

/// <summary>The import id a bank file's row takes (docs/SPEC.md 4.31, "Which rows are new").</summary>
public static class FileRows
{
    public const string ImportIdPrefix = "file:";

    /// <summary>
    /// <c>file:</c> and base64url SHA-256 of the account's id, the date (<c>yyyy-MM-dd</c>), the amount in cents and
    /// <paramref name="occurrence"/> (1-based: which this row is among the file's rows with that date and amount, in file order),
    /// each on its own line. The description takes no part, so the same transaction in either format, or in two overlapping
    /// exports, has the same id.
    /// </summary>
    public static string ImportIdFor(Guid accountId, DateOnly date, long amountCents, int occurrence)
    {
        if (occurrence < 1) throw new ArgumentOutOfRangeException(nameof(occurrence), "An occurrence counts from one.");
        var text = string.Join('\n', accountId.ToString("D"), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            amountCents.ToString(CultureInfo.InvariantCulture), occurrence.ToString(CultureInfo.InvariantCulture));
        return ImportIdPrefix + WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
