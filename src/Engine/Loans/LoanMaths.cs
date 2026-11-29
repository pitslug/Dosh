namespace Budgeting.Engine.Loans;

/// <summary>How one loan repayment divides between interest and principal.</summary>
/// <param name="Interest">The interest charged for the period.</param>
/// <param name="Principal">
/// The part of the repayment that reduces the balance owing. Negative if the repayment is less than the interest.
/// </param>
public readonly record struct RepaymentSplit(Money Interest, Money Principal);

/// <summary>Loan arithmetic (spec 2.5). Rates are integer basis points: 5.50% is 550.</summary>
public static class LoanMaths
{
    /// <summary>
    /// Splits a repayment into interest and principal.
    /// <c>interest = balanceOwing x rateBasisPoints / (10000 x periodsPerYear)</c>, rounded half away from zero;
    /// <c>principal = repayment - interest</c>.
    /// </summary>
    /// <param name="balanceOwing">
    /// The amount owed, as a positive number. With a linked offset account, pass the balance owing less the offset
    /// balance, floored at zero.
    /// </param>
    /// <param name="rateBasisPoints">The annual rate in basis points.</param>
    /// <param name="periodsPerYear">Repayments per year: 52 weekly, 26 fortnightly, 12 monthly.</param>
    /// <param name="repayment">The repayment amount.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The balance or rate is negative, or there are no periods per year.
    /// </exception>
    public static RepaymentSplit SplitRepayment(Money balanceOwing, int rateBasisPoints, int periodsPerYear, Money repayment)
    {
        if (balanceOwing.IsNegative) throw new ArgumentOutOfRangeException(nameof(balanceOwing), "Balance owing cannot be negative.");
        if (rateBasisPoints < 0) throw new ArgumentOutOfRangeException(nameof(rateBasisPoints), "Rate cannot be negative.");
        if (periodsPerYear <= 0) throw new ArgumentOutOfRangeException(nameof(periodsPerYear), "There must be at least one period a year.");

        var interest = balanceOwing.MultiplyRatio(rateBasisPoints, 10_000L * periodsPerYear);
        return new RepaymentSplit(interest, repayment - interest);
    }
}
