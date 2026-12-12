using System.Globalization;
using System.Numerics;

namespace Budgeting.Engine.Loans;

public static partial class LoanSimulator
{
    /// <summary>10,000 basis points x 365 days: what a day-by-day total of cents x basis points is divided by once.</summary>
    internal const long DayDivisor = 3_650_000;

    internal const string TooLargeWords = "These figures grow too large to project.";

    /// <summary>
    /// The annuity P x r / (1 - (1 + r)^-n), r = rate / (10,000 x periods a year), rounded up to the cent and worked exactly;
    /// at 0% it is P / n rounded up. Fewer than one period counts as one.
    /// </summary>
    internal static long Annuity(long principal, int rateBasisPoints, int periodsPerYear, int periods) =>
        new AnnuityTable(periodsPerYear).Annuity(principal, rateBasisPoints, periods);

    /// <summary>A period's interest: its day-by-day total of (cents x basis points) divided once, half away from zero.</summary>
    internal static long PeriodInterest(Int128 dayTotal) => RoundDiv(dayTotal, DayDivisor);

    /// <summary>Divides, rounding half away from zero. The result must fit in a long.</summary>
    internal static long RoundDiv(Int128 numerator, long denominator)
    {
        Int128 den = denominator;
        if (den < 0) { numerator = -numerator; den = -den; }
        var q = numerator / den;
        var r = numerator % den;
        if (Int128.Abs(r) * 2 >= den) q += numerator < 0 ? -1 : 1;
        return checked((long)q);
    }

    /// <summary>Multiplies by numerator / denominator, half away from zero (<see cref="Money.MultiplyRatio"/>).</summary>
    internal static long Ratio(long cents, long numerator, long denominator) =>
        Money.FromCents(cents).MultiplyRatio(numerator, denominator).Cents;

    /// <summary>
    /// Whole months from one date to a later one, a month counted when the later date's day is on or after the earlier's;
    /// zero when the second date is not later.
    /// </summary>
    internal static LoanSimulationDuration DurationBetween(DateOnly from, DateOnly to)
    {
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month - (to.Day < from.Day ? 1 : 0);
        if (months < 0) months = 0;
        return new LoanSimulationDuration(months / 12, months % 12);
    }

    internal static int PeriodsPerYear(LoanSimulationFrequency frequency) => frequency switch
    {
        LoanSimulationFrequency.Weekly => 52,
        LoanSimulationFrequency.Fortnightly => 26,
        _ => 12,
    };

    /// <summary>The kth repayment date (0 is the first): whole weeks or fortnights, or calendar months keeping the day.</summary>
    internal static DateOnly RepaymentDate(DateOnly first, LoanSimulationFrequency frequency, int k) => frequency switch
    {
        LoanSimulationFrequency.Weekly => first.AddDays(7 * k),
        LoanSimulationFrequency.Fortnightly => first.AddDays(14 * k),
        _ => first.AddMonths(k),
    };

    /// <summary>
    /// The latest a first repayment may be (SPEC 4.27, "The inputs"): one period after the start, 7 or 14 days or a calendar
    /// month keeping the day. The first repayment when none is given, and the one rule the API's start from a loan reads.
    /// </summary>
    public static DateOnly LatestFirstRepayment(DateOnly startDate, LoanSimulationFrequency frequency) =>
        RepaymentDate(startDate, frequency, 1);

    internal static LoanSimulationRefusedException TooLarge() => new(TooLargeWords);

    /// <summary>Stops the run when a figure passes 10^15 cents either way.</summary>
    internal static long Guard(long cents) =>
        cents > MaxFigureCents || cents < -MaxFigureCents ? throw TooLarge() : cents;

    // ---------- words ----------

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>"$1,234.56", or "−$1,234.56" with a real minus sign.</summary>
    internal static string MoneyWords(long cents)
    {
        var abs = cents < 0 ? -(Int128)cents : cents;
        var dollars = (long)(abs / 100);
        var rest = (int)(abs % 100);
        return (cents < 0 ? "−$" : "$") + dollars.ToString("N0", Invariant) + "." + rest.ToString("00", Invariant);
    }

    /// <summary>A rate to two places: "6.10%".</summary>
    internal static string RateWords(int basisPoints) =>
        (basisPoints / 100).ToString(Invariant) + "." + (basisPoints % 100).ToString("00", Invariant) + "%";

    /// <summary>A bound with no trailing zeros: "0.01%", "20%", "−20%".</summary>
    internal static string BoundWords(int basisPoints)
    {
        var abs = Math.Abs(basisPoints);
        var text = (abs / 100).ToString(Invariant);
        var rest = abs % 100;
        if (rest != 0) text += "." + rest.ToString("00", Invariant).TrimEnd('0');
        return (basisPoints < 0 ? "−" : "") + text + "%";
    }

    /// <summary>"15 Jul 2026".</summary>
    internal static string DateWords(DateOnly date) => date.ToString("d MMM yyyy", Invariant);

    internal static string PeriodWords(LoanSimulationFrequency frequency) => frequency switch
    {
        LoanSimulationFrequency.Weekly => "week",
        LoanSimulationFrequency.Fortnightly => "fortnight",
        _ => "month",
    };
}

/// <summary>
/// Exact annuities for one run, keeping each power it works out: rate changes fall on the same days in every projection,
/// so (1 + r)^n is worked once per rate and count of periods.
/// </summary>
internal sealed class AnnuityTable(int periodsPerYear)
{
    private readonly Dictionary<(int Rate, int Periods), (BigInteger Grown, BigInteger Base, long B, long D)> _powers = new();

    public long Annuity(long principal, int rateBasisPoints, int periods)
    {
        if (periods < 1) periods = 1;
        if (principal <= 0) return 0;
        if (rateBasisPoints == 0) return LoanSimulator.Guard(Money.FromCents(principal).DivideCeiling(periods).Cents);

        if (!_powers.TryGetValue((rateBasisPoints, periods), out var p))
        {
            // r = b / d in lowest terms, so (1 + r)^n = (d + b)^n / d^n.
            long b = rateBasisPoints, d = 10_000L * periodsPerYear;
            var g = (long)BigInteger.GreatestCommonDivisor(b, d);
            b /= g;
            d /= g;
            p = (BigInteger.Pow(d + b, periods), BigInteger.Pow(d, periods), b, d);
            _powers[(rateBasisPoints, periods)] = p;
        }

        // P x b x (d + b)^n / (d x ((d + b)^n - d^n)), rounded up.
        var numerator = principal * (BigInteger)p.B * p.Grown;
        var denominator = p.D * (p.Grown - p.Base);
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        if (remainder.Sign > 0) quotient += 1;
        if (quotient > LoanSimulator.MaxFigureCents) throw LoanSimulator.TooLarge();
        return (long)quotient;
    }
}
