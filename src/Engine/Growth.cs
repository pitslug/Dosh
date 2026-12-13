namespace Budgeting.Engine;

/// <summary>
/// How a value grows at a yearly rate (docs/SPEC.md 4.27, the property; 4.29, growth a year): compounding on each anniversary
/// of its first date (that date plus 12, 24, ... months, so 29 February's falls on 28 February in other years), each
/// anniversary's product rounded to the cent half away from zero, and a straight line between anniversaries: the value at the
/// last anniversary x (1 + g x days since / 365). The loan simulator grows a property through <see cref="Anniversary"/> and
/// <see cref="Between"/>, and growth a year searches the same rule, so a growth read from a history and fed back into the
/// simulator reproduces it. Integers only, 128-bit intermediates.
/// </summary>
public static class Growth
{
    /// <summary>10,000 basis points x 365 days: what the straight line's (cents x basis points x days) is divided by.</summary>
    public const long DayDivisor = 3_650_000;

    /// <summary>The lowest rate searched: a value grown to nothing in a year.</summary>
    public const int LowestBp = -10_000;

    /// <summary>The highest rate searched; a value no rate up to it reaches is too fast to say.</summary>
    public const int HighestBp = 1_000_000;

    /// <summary>The value at an anniversary: the last one's x (10,000 + g) / 10,000, rounded to the cent half away from zero.</summary>
    public static long Anniversary(long baseCents, int growthBp) => checked((long)AnniversaryCore(baseCents, growthBp));

    /// <summary>
    /// The value <paramref name="days"/> after the last anniversary, before the next: the base plus the base x g x days /
    /// (10,000 x 365), the growth rounded to the cent half away from zero.
    /// </summary>
    public static long Between(long baseCents, int growthBp, int days) => checked((long)BetweenCore(baseCents, growthBp, days));

    /// <summary>The <paramref name="n"/>th anniversary of <paramref name="from"/> (the 0th is the date itself).</summary>
    public static DateOnly AnniversaryOf(DateOnly from, int n) => from.AddMonths(12 * n);

    /// <summary>
    /// <paramref name="fromCents"/> on <paramref name="fromDate"/> grown at <paramref name="growthBp"/> a year to
    /// <paramref name="day"/> (on or after it): compounded on every anniversary up to and including the day, then a straight
    /// line from the last.
    /// </summary>
    public static long ValueAt(long fromCents, int growthBp, DateOnly fromDate, DateOnly day)
    {
        if (day < fromDate) throw new ArgumentOutOfRangeException(nameof(day), "The day is before the first date.");
        return checked((long)Grow(fromCents, growthBp, fromDate, day, cap: null));
    }

    /// <summary>
    /// Growth a year (docs/SPEC.md 4.29): the whole basis points g from -10,000 to 1,000,000 at which
    /// <paramref name="fromCents"/> on <paramref name="fromDate"/>, grown by this rule, comes nearest to
    /// <paramref name="toCents"/> on <paramref name="toDate"/>; of rates equally near, the one nearest zero, so an unchanged
    /// value reads 0 however short the gap. Null when the later date is not after the earlier, when the first value is 0 or
    /// less, when the later one is below 0, or when no rate up to 1,000,000 reaches the later value (too fast to say).
    /// </summary>
    public static int? AnnualRateBp(long fromCents, long toCents, DateOnly fromDate, DateOnly toDate)
    {
        if (toDate <= fromDate || fromCents <= 0 || toCents < 0) return null;

        // The grown value never falls as g rises (each step is a non-decreasing function of the base and of g for a base of 0
        // or more and g of -10,000 or more). It is held at a cap above which every value is further from toCents than any
        // value below it can be: 2 x max(from, to) + 1. While g is 0 or more a value past the cap never comes back under it, so
        // the capped value is min(true value, cap); while g is below 0 the value never rises above fromCents. Nothing overflows.
        Int128 cap = 2 * (Int128)Math.Max(fromCents, toCents) + 1;
        Int128 At(int g) => Grow(fromCents, g, fromDate, toDate, cap);

        if (At(HighestBp) < toCents) return null; // no rate reaches it: too fast to say

        // lo: the lowest rate whose value reaches toCents. Every rate below it falls short, the nearest of them having the
        // value of lo - 1. Rates with one value form a run, so the rates nearest toCents are the run of lo's value, the run of
        // lo - 1's, or both (one run of rates, since they meet); of them the answer is the one nearest zero.
        var lo = FirstReaching(toCents, LowestBp, HighestBp, At);
        var above = At(lo);
        int first = lo, last = LastWith(above, lo, HighestBp, At);
        if (lo > LowestBp)
        {
            var below = At(lo - 1);
            var shortBy = toCents - below;
            var overBy = above - toCents;
            if (shortBy <= overBy) first = FirstReaching(below, LowestBp, lo - 1, At);
            if (shortBy < overBy) last = lo - 1;
        }
        return Math.Clamp(0, first, last);
    }

    /// <summary>The lowest g in [lo, hi] whose value is at least <paramref name="value"/>, given that hi's is.</summary>
    private static int FirstReaching(Int128 value, int lo, int hi, Func<int, Int128> at)
    {
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (at(mid) >= value) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>The highest g in [lo, hi] whose value is at most <paramref name="value"/>, given that lo's is.</summary>
    private static int LastWith(Int128 value, int lo, int hi, Func<int, Int128> at)
    {
        while (lo < hi)
        {
            var mid = lo + (hi - lo + 1) / 2;
            if (at(mid) <= value) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>The rule itself, in 128 bits; with a cap, the value is held there once it passes it.</summary>
    private static Int128 Grow(long fromCents, int growthBp, DateOnly fromDate, DateOnly day, Int128? cap)
    {
        Int128 value = fromCents;
        var last = fromDate;
        for (var n = 1; ; n++)
        {
            var next = AnniversaryOf(fromDate, n);
            if (next > day) break;
            value = AnniversaryCore(value, growthBp);
            last = next;
            if (cap is { } c && value > c) return c;
        }
        value = BetweenCore(value, growthBp, day.DayNumber - last.DayNumber);
        return cap is { } top && value > top ? top : value;
    }

    private static Int128 AnniversaryCore(Int128 baseCents, int growthBp) => RoundDiv(checked(baseCents * (10_000 + growthBp)), 10_000);

    private static Int128 BetweenCore(Int128 baseCents, int growthBp, int days) =>
        checked(baseCents + RoundDiv(checked(baseCents * growthBp * days), DayDivisor));

    /// <summary>Divides by a positive denominator, rounding half away from zero.</summary>
    private static Int128 RoundDiv(Int128 numerator, long denominator)
    {
        var q = Int128.DivRem(numerator, denominator);
        if (Int128.Abs(q.Remainder) * 2 >= denominator) return q.Quotient + (numerator < 0 ? -1 : 1);
        return q.Quotient;
    }
}
