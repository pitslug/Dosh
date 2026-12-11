namespace Budgeting.Engine.Loans;

/// <summary>How often a simulated loan is repaid (SPEC 4.27).</summary>
public enum LoanSimulationFrequency
{
    /// <summary>Every 7 days: 52 periods a year.</summary>
    Weekly,
    /// <summary>Every 14 days: 26 periods a year.</summary>
    Fortnightly,
    /// <summary>Every calendar month, keeping the day: 12 periods a year.</summary>
    Monthly,
}

/// <summary>Where the yearly bonus goes.</summary>
public enum LoanSimulationBonusTo
{
    /// <summary>Straight off the loan, never more than is owing.</summary>
    Loan,
    /// <summary>Into the offset account.</summary>
    Offset,
}

/// <summary>A dated amount: a lump sum or a redraw.</summary>
public sealed record LoanSimulationDatedAmount(DateOnly Date, long Cents);

/// <summary>A rate from a date. <paramref name="FromLoan"/> only marks where it came from; the sums ignore it.</summary>
public sealed record LoanSimulationRateChange(DateOnly Date, int RateBasisPoints, bool FromLoan);

/// <summary>The yearly bonus: paid on <paramref name="FirstDate"/> and each anniversary of it.</summary>
public sealed record LoanSimulationBonus(long Cents, DateOnly FirstDate, int GrowthBp, LoanSimulationBonusTo To);

/// <summary>The property the loan is against.</summary>
public sealed record LoanSimulationProperty(long ValueCents, int GrowthBp);

/// <summary>The borrowing headroom finder's own boxes; each may be null (a null max LVR means 8,000, 80%).</summary>
public sealed record LoanSimulationHeadroom(long? Cents, int? MaxLvrBp, DateOnly? ByDate);

/// <summary>
/// Debt recycling. <paramref name="RateBasisPoints"/> null means the home loan's rate on each day; a null
/// <paramref name="MaxLvrBp"/> means 8,000 (80%).
/// </summary>
public sealed record LoanSimulationRecycling(
    bool On,
    int ShareBp,
    long FixedYearCents,
    int? MaxLvrBp,
    int? RateBasisPoints,
    int YieldBp,
    int GrowthBp,
    int TaxBp);

/// <summary>
/// One simulation's inputs (SPEC 4.27 <c>LoanSimulationInputs</c>): money in cents, rates and growth in basis points.
/// Exactly one of <see cref="TermMonths"/> and <see cref="MinimumCents"/> is given. While <see cref="Advanced"/> is false
/// every Advanced input (growth, bonus, redraws, property, headroom, recycling) is kept but left out of every figure and
/// every refusal.
/// </summary>
public sealed record LoanSimulationInputs
{
    /// <summary>What is owing on <see cref="StartDate"/>, above 0.</summary>
    public required long BalanceCents { get; init; }
    /// <summary>The rate from the start, 0 to 10,000.</summary>
    public required int RateBasisPoints { get; init; }
    public required LoanSimulationFrequency Frequency { get; init; }
    /// <summary>The day the balance is as at.</summary>
    public required DateOnly StartDate { get; init; }
    /// <summary>After the start and no more than one period after it; null means one period after.</summary>
    public DateOnly? FirstRepayment { get; init; }
    /// <summary>The remaining term, 1 to 600 months.</summary>
    public int? TermMonths { get; init; }
    /// <summary>The lender's minimum repayment, from which the term is worked out.</summary>
    public long? MinimumCents { get; init; }
    /// <summary>The offset balance today, 0 or more.</summary>
    public long OffsetCents { get; init; }
    /// <summary>Added to the offset each month; negative takes money out.</summary>
    public long OffsetMonthlyCents { get; init; }
    /// <summary>Your repayment per period; null pays the minimum.</summary>
    public long? RepaymentCents { get; init; }
    public IReadOnlyList<LoanSimulationDatedAmount> LumpSums { get; init; } = [];
    public IReadOnlyList<LoanSimulationRateChange> RateChanges { get; init; } = [];
    /// <summary>The Simple and Advanced switch.</summary>
    public bool Advanced { get; init; }
    public int RepaymentGrowthBp { get; init; }
    public int OffsetGrowthBp { get; init; }
    public LoanSimulationBonus? Bonus { get; init; }
    public IReadOnlyList<LoanSimulationDatedAmount> Redraws { get; init; } = [];
    public LoanSimulationProperty? Property { get; init; }
    public LoanSimulationHeadroom? Headroom { get; init; }
    public LoanSimulationRecycling? Recycling { get; init; }
}
