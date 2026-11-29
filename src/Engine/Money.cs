namespace Budgeting.Engine;

/// <summary>
/// An amount of money in whole cents. All arithmetic is integer arithmetic.
/// Nothing in the engine may use float, double or decimal for money.
/// </summary>
public readonly record struct Money(long Cents) : IComparable<Money>
{
    public static readonly Money Zero = new(0);

    public static Money FromCents(long cents) => new(cents);

    public bool IsZero => Cents == 0;
    public bool IsNegative => Cents < 0;
    public bool IsPositive => Cents > 0;

    public static Money operator +(Money a, Money b) => new(checked(a.Cents + b.Cents));
    public static Money operator -(Money a, Money b) => new(checked(a.Cents - b.Cents));
    public static Money operator -(Money a) => new(checked(-a.Cents));
    public static Money operator *(Money a, long factor) => new(checked(a.Cents * factor));
    public static Money operator *(long factor, Money a) => a * factor;
    public static bool operator <(Money a, Money b) => a.Cents < b.Cents;
    public static bool operator >(Money a, Money b) => a.Cents > b.Cents;
    public static bool operator <=(Money a, Money b) => a.Cents <= b.Cents;
    public static bool operator >=(Money a, Money b) => a.Cents >= b.Cents;

    public int CompareTo(Money other) => Cents.CompareTo(other.Cents);

    public static Money Min(Money a, Money b) => a <= b ? a : b;
    public static Money Max(Money a, Money b) => a >= b ? a : b;

    /// <summary>The amount, or zero if it is negative.</summary>
    public Money ClampToZero() => IsNegative ? Zero : this;

    /// <summary>
    /// Multiplies by numerator/denominator, rounding half away from zero.
    /// Use this for every division of money so the rounding rule is the same everywhere.
    /// </summary>
    public Money MultiplyRatio(long numerator, long denominator)
    {
        if (denominator == 0) throw new DivideByZeroException();
        Int128 product = (Int128)Cents * numerator;
        Int128 den = denominator;
        if (den < 0) { product = -product; den = -den; }
        Int128 quotient = product / den;
        Int128 remainder = product % den;
        if (Int128.Abs(remainder) * 2 >= den) quotient += product < 0 ? -1 : 1;
        return new Money(checked((long)quotient));
    }

    /// <summary>Divides, rounding half away from zero.</summary>
    public Money DivideRounded(long divisor) => MultiplyRatio(1, divisor);

    /// <summary>Divides, rounding up to the next cent (towards positive infinity).</summary>
    public Money DivideCeiling(long divisor)
    {
        if (divisor <= 0) throw new ArgumentOutOfRangeException(nameof(divisor));
        long q = Math.DivRem(Cents, divisor, out long r);
        return new Money(r > 0 ? q + 1 : q);
    }

    /// <summary>
    /// Splits the amount into <paramref name="parts"/> amounts that add up exactly to the total.
    /// Any leftover cents go to the earliest parts.
    /// </summary>
    public Money[] Split(int parts)
    {
        if (parts <= 0) throw new ArgumentOutOfRangeException(nameof(parts));
        long sign = Cents < 0 ? -1 : 1;
        long abs = Math.Abs(Cents);
        long each = abs / parts;
        long extra = abs % parts;
        var result = new Money[parts];
        for (int i = 0; i < parts; i++) result[i] = new Money(sign * (each + (i < extra ? 1 : 0)));
        return result;
    }

    public override string ToString() => Cents.ToString(System.Globalization.CultureInfo.InvariantCulture) + "c";
}
