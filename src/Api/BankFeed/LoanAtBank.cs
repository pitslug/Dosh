using System.Globalization;
using Budgeting.Api.Accounts;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// A loan's figures at its bank (docs/SPEC.md 4.25 "Fill in from bank"), each null or empty when the bank gives none that can
/// be read. For showing only: nothing of it is stored.
/// </summary>
public sealed record LoanAtBank(IReadOnlyList<LoanAtBank.Rate> Rates, long? MinRepaymentCents, LoanFrequency? Frequency, DateOnly? NextRepayment)
{
    private const int MaxRates = 4;

    /// <summary><see cref="Kind"/> is "fixed", "variable" or null.</summary>
    public sealed record Rate(int RateBasisPoints, string? Kind);

    internal static LoanAtBank From(OpenfeedLoan bank) => new(
        bank.Rates.Select(r => TryReadRate(r.Rate, out var rate) ? new Rate(rate, KindOf(r.Type)) : null).OfType<Rate>().Distinct().Take(MaxRates).ToList(),
        (bank.Currency is null || string.Equals(bank.Currency, "AUD", StringComparison.Ordinal))
            && FeedAmounts.TryParseCents(bank.MinInstalment, out var cents) && cents > 0 ? cents : null,
        bank.RepaymentFrequency switch
        {
            "P7D" or "P1W" => LoanFrequency.Weekly,
            "P14D" or "P2W" => LoanFrequency.Fortnightly,
            "P1M" => LoanFrequency.Monthly,
            _ => null,
        },
        DateOnly.TryParseExact(bank.NextInstalmentDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var next)
            && next >= DateBounds.Min && next <= DateBounds.Max ? next : null);

    private static string? KindOf(string? type) => type?.ToUpperInvariant() switch { "FIXED" => "fixed", "VARIABLE" => "variable", _ => null };

    /// <summary>
    /// A rate's text as whole basis points, rounded half up, without floating point: digits, optionally a <c>.</c> and more
    /// digits, 0 to 100%. openfeed documents a percentage ("4.50") and the CDR standards a fraction ("0.0450"), so a value
    /// below 0.5 is read as a fraction: no loan charges less than half a percent.
    /// </summary>
    internal static bool TryReadRate(string? text, out int basisPoints)
    {
        basisPoints = 0;
        if (string.IsNullOrEmpty(text)) return false;
        var dot = text.IndexOf('.');
        var whole = (dot < 0 ? text : text[..dot]).TrimStart('0');
        var decimals = dot < 0 ? "" : text[(dot + 1)..];
        if (dot == 0 || dot == text.Length - 1 || whole.Length > 3) return false;
        if (!text.All(c => c is '.' or (>= '0' and <= '9')) || decimals.Contains('.')) return false;

        // Basis points are the second decimal of a percentage and the fourth of a fraction; the digit after decides the rounding.
        var places = whole.Length == 0 && (decimals.Length == 0 || decimals[0] < '5') ? 4 : 2;
        foreach (var digit in whole + decimals.PadRight(places, '0')[..places]) basisPoints = basisPoints * 10 + (digit - '0');
        if (decimals.Length > places && decimals[places] >= '5') basisPoints++;
        return basisPoints <= LoanRate.MaxBasisPoints;
    }
}
