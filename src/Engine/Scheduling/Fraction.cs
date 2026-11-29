namespace Budgeting.Engine.Scheduling;

/// <summary>
/// An exact rational number, such as 52/3 occurrences a year. Always stored reduced to lowest terms
/// with a positive denominator, so two equal fractions compare equal.
/// </summary>
public readonly record struct Fraction
{
    /// <summary>Creates numerator/denominator, reduced. The denominator must not be zero.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The denominator is zero.</exception>
    public Fraction(long numerator, long denominator)
    {
        if (denominator == 0) throw new ArgumentOutOfRangeException(nameof(denominator), "Denominator must not be zero.");
        if (denominator < 0)
        {
            numerator = checked(-numerator);
            denominator = checked(-denominator);
        }
        long gcd = Gcd(Math.Abs(numerator), denominator);
        Numerator = numerator / gcd;
        Denominator = denominator / gcd;
    }

    /// <summary>The top of the fraction. Carries the sign.</summary>
    public long Numerator { get; }

    /// <summary>The bottom of the fraction. Always positive.</summary>
    public long Denominator { get; }

    /// <summary>The fraction as text, for example 52/3 or 26/1.</summary>
    public override string ToString() =>
        Numerator.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
        Denominator.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a == 0 ? 1 : a;
    }
}
