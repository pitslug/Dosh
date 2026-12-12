using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Accounts;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.BankFeed;

/// <summary>One bank transaction as an ingest row (docs/SPEC.md 4.18 "Pulling", step 4). <see cref="PayeeName"/> may be empty (no payee).</summary>
public sealed record FeedRow(string ImportId, DateOnly Date, long AmountCents, string PayeeName, string? Memo);

/// <summary>Why a bank transaction was not kept (docs/SPEC.md 4.18 "Pulling", step 3). Counted for the log, never stored.</summary>
public enum FeedSkip { Pending, BeforeStart, NoDate, BadAmount, NotAud, NoId }

/// <summary>
/// The pure mapping from an openfeed transaction to an ingest row (docs/SPEC.md 4.18 "Pulling", steps 3 and 4). Checked in
/// this order: a transaction id (<see cref="FeedSkip.NoId"/>: nothing could tell it from another), posted only (anything but <c>POSTED</c> is <see cref="FeedSkip.Pending"/>), a date (<see cref="FeedSkip.NoDate"/>),
/// on or after the start date, an amount that reads, Australian dollars (a missing currency is taken as AUD).
/// </summary>
public static class FeedRows
{
    public const string ImportIdPrefix = "bank-feed:";
    private const string Posted = "POSTED";

    public static (FeedRow? Row, FeedSkip? Skip) Map(OpenfeedTransaction t, string bankAccountId, DateOnly startDate, TimeZoneInfo zone)
    {
        if (string.IsNullOrEmpty(t.Id)) return (null, FeedSkip.NoId);
        if (!string.Equals(t.Status, Posted, StringComparison.Ordinal)) return (null, FeedSkip.Pending);
        if (DateOf(t, zone) is not { } date) return (null, FeedSkip.NoDate);
        if (date < startDate) return (null, FeedSkip.BeforeStart);
        if (!FeedAmounts.TryParseCents(t.Amount, out var cents)) return (null, FeedSkip.BadAmount);
        if (t.Currency is not null && !string.Equals(t.Currency, "AUD", StringComparison.Ordinal)) return (null, FeedSkip.NotAud);

        var merchant = Squeeze(t.MerchantName);
        var fromMerchant = !string.IsNullOrEmpty(merchant);
        var payee = fromMerchant ? merchant! : Squeeze(t.Description) ?? "";
        var memo = fromMerchant ? Squeeze(t.Description) : Squeeze(t.Reference);
        return (new FeedRow(ImportIdFor(bankAccountId, t.Id), date, cents, Cut(payee, FieldLimits.Name), memo is null ? null : Cut(memo, FieldLimits.Memo)), null);
    }

    /// <summary><c>bank-feed:</c> and base64url SHA-256 of the bank account id, a newline and the transaction id: one bank account's transaction, without naming either.</summary>
    public static string ImportIdFor(string bankAccountId, string transactionId) =>
        ImportIdPrefix + WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(bankAccountId + "\n" + transactionId)));

    /// <summary>
    /// The first of <c>postedDateTime</c>, <c>executionDateTime</c>, <c>valueDateTime</c> and <c>transactionDate</c> that
    /// reads and lies within <see cref="DateBounds"/>. A date-time with a non-zero offset of its own keeps the date it names at
    /// that offset (the bank's local date); one in UTC (<c>Z</c> or a zero offset) or with no offset is taken as its date in
    /// <paramref name="zone"/>, the server's. A plain date is taken as it is.
    /// </summary>
    private static DateOnly? DateOf(OpenfeedTransaction t, TimeZoneInfo zone)
    {
        foreach (var text in new[] { t.PostedDateTime, t.ExecutionDateTime, t.ValueDateTime, t.TransactionDate })
        {
            if (Read(text, zone) is { } date && date >= DateBounds.Min && date <= DateBounds.Max) return date;
        }
        return null;
    }

    private static DateOnly? Read(string? text, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plain)) return plain;
        if (text.Length < 11 || text[10] is not ('T' or 't')) return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)) return null;
        // Far outside the bounds either way: never converted, since a zone shift at the edge of the calendar throws.
        if (moment.Year is < 1899 or > 3000) return null;
        // The time part carries a sign only as an offset ("+11:00", "-05:00"): a non-zero one keeps the bank's own date. A
        // zero offset ("+00:00", "-00:00") is UTC, as Z is.
        var time = text[11..];
        if ((time.Contains('+') || time.Contains('-')) && moment.Offset != TimeSpan.Zero) return DateOnly.FromDateTime(moment.DateTime);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, zone).DateTime);
    }

    /// <summary>
    /// Text from the bank as it is stored: trimmed, with every run of white space or control characters (banks pad fields
    /// with dozens of spaces; Postgres refuses NUL in text, sqlite does not) closed to one space. Null stays null.
    /// </summary>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        var builder = new StringBuilder(text.Length);
        var gap = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                gap = builder.Length > 0;
                continue;
            }
            if (gap) builder.Append(' ');
            gap = false;
            builder.Append(c);
        }
        return builder.ToString();
    }

    /// <summary><see cref="Clean"/>, before any cut.</summary>
    private static string? Squeeze(string? text) => Clean(text);

    /// <summary>At most <paramref name="max"/> characters, never ending half way through a surrogate pair.</summary>
    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..length].TrimEnd();
    }
}
