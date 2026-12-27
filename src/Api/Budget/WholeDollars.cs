using Budgeting.Api.Reports;

namespace Budgeting.Api.Budget;

/// <summary>
/// Figures in whole dollars that add up (docs/SPEC.md 4.46): a total rounded once, then shared among its parts, each its own exact
/// figure rounded down or up. Amounts are integer cents over a number of months (1 for a month's own figure, more for an average),
/// so nothing is rounded before the dollar; every answer is cents and a multiple of 100.
/// </summary>
public static class WholeDollars
{
    private const int CentsPerDollar = 100;

    /// <summary><paramref name="cents"/> a month over <paramref name="months"/>, to the dollar, half away from zero.</summary>
    /// <exception cref="OverflowException">The figure does not fit.</exception>
    public static long Round(long cents, int months) => checked(Rounding.HalfAwayFromZero(cents, Unit(months)) * CentsPerDollar);

    /// <summary>
    /// Shares <paramref name="totalCents"/> among <paramref name="parts"/>: each rounded down, then the dollars still missing given one
    /// each to the largest remainders, ties in the order given. The total is the exact sum of the parts rounded down or up (what
    /// <see cref="Round"/> gives, or a share given here), so a part that is a whole number of dollars already is never changed.
    /// </summary>
    /// <exception cref="ArgumentException">The total is not the parts' sum rounded down or up.</exception>
    public static long[] Split(long totalCents, IReadOnlyList<long> parts, int months)
    {
        var unit = Unit(months);
        var down = new long[parts.Count];
        var left = new long[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            down[i] = Math.DivRem(parts[i], unit, out left[i]);
            if (left[i] >= 0) continue;
            down[i]--;
            left[i] += unit;
        }
        var missing = totalCents / CentsPerDollar - down.Aggregate(0L, (sum, d) => checked(sum + d));
        if (missing < 0 || missing > left.Count(l => l > 0))
            throw new ArgumentException($"The parts cannot be rounded to {totalCents} cents.", nameof(totalCents));
        foreach (var i in Enumerable.Range(0, parts.Count).OrderByDescending(i => left[i]).ThenBy(i => i).Take((int)missing)) down[i]++;
        return down.Select(d => checked(d * CentsPerDollar)).ToArray();
    }

    private static long Unit(int months)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(months);
        return (long)months * CentsPerDollar;
    }
}
