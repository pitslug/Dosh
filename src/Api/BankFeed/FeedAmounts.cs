using Budgeting.Api.Import;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Reads an amount openfeed sends as a decimal string (docs/SPEC.md 4.18 "Pulling", step 3) into whole cents without
/// floating point: an optional sign, at least one ASCII digit, and optionally a <c>.</c> followed by one or two digits and then only zeros
/// (a non-zero digit past the second decimal is a fraction of a cent, refused).
/// Nothing else is read (no spaces, exponent, thousands separator or comma). The result is bounded by
/// <see cref="ImportPlanner.MaxCents"/> either way, because the engine's arithmetic is checked. Also used for the bank's
/// balance figures, which are kept only when they read.
/// </summary>
public static class FeedAmounts
{
    public static bool TryParseCents(string? text, out long cents)
    {
        cents = 0;
        if (string.IsNullOrEmpty(text)) return false;
        var i = 0;
        var negative = false;
        if (text[0] is '+' or '-')
        {
            negative = text[0] == '-';
            i = 1;
        }

        long whole = 0;
        var digits = 0;
        for (; i < text.Length && IsDigit(text[i]); i++, digits++)
        {
            whole = whole * 10 + (text[i] - '0');
            // Past the bound already: stop before the arithmetic could overflow.
            if (whole > ImportPlanner.MaxCents / 100) return false;
        }
        if (digits == 0) return false;

        long fraction = 0;
        if (i < text.Length)
        {
            if (text[i] != '.') return false;
            i++;
            var decimals = 0;
            for (; i < text.Length && IsDigit(text[i]); i++, decimals++)
            {
                // Past the second decimal only zeros may follow: they change nothing ("12.5000" is 1250 cents).
                if (decimals >= 2)
                {
                    if (text[i] != '0') return false;
                    continue;
                }
                fraction = fraction * 10 + (text[i] - '0');
            }
            if (decimals == 0 || i != text.Length) return false;
            if (decimals == 1) fraction *= 10;
        }

        var magnitude = whole * 100 + fraction;
        if (magnitude > ImportPlanner.MaxCents) return false;
        cents = negative ? -magnitude : magnitude;
        return true;
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';
}
