namespace Budgeting.Engine.Loans;

/// <summary>
/// A simulation the engine will not run, with plain words naming the box (SPEC 4.27: 400 <c>simulation_invalid</c>).
/// </summary>
public sealed class LoanSimulationRefusedException : Exception
{
    public LoanSimulationRefusedException(string words) : base(words) => Words = words;

    /// <summary>The words a person reads.</summary>
    public string Words { get; }
}

/// <summary>Whole months between two dates, as years and months.</summary>
public sealed record LoanSimulationDuration(int Years, int Months);

/// <summary>The time between paying off with and without debt recycling; <paramref name="Later"/> when recycling is later.</summary>
public sealed record LoanSimulationPaidOffChange(int Years, int Months, bool Later);

/// <summary>The time between the sell-down date and <c>comparedWith</c>; <paramref name="Earlier"/> when selling down is earlier.</summary>
public sealed record LoanSimulationSellDownChange(int Years, int Months, bool Earlier);

/// <summary>The loan's term as worked out.</summary>
/// <param name="Periods">How many repayments.</param>
/// <param name="EndDate">The last of them.</param>
/// <param name="MinimumCents">The minimum at the start: the one given, or the annuity for the term.</param>
public sealed record LoanSimulationTerm(int Periods, DateOnly EndDate, long MinimumCents);

/// <summary>The four tiles. A date is null where there is none.</summary>
public sealed record LoanSimulationTiles(
    DateOnly? PaidOff,
    LoanSimulationDuration? PaidOffIn,
    DateOnly? EffectivelyPaidOff,
    DateOnly? MinimumPaidOff,
    bool Cleared,
    LoanSimulationDuration TimeSaved,
    long TotalInterestCents,
    long MinimumTotalInterestCents,
    long InterestSavedCents,
    long RepaymentNowCents,
    long MinimumNowCents,
    long AboveMinimumCents);

/// <summary>A projection at one date. Property, split, portfolio and LVR are zero or null without Advanced.</summary>
public sealed record LoanSimulationPoint(
    DateOnly Date,
    long BalanceCents,
    long OffsetCents,
    long NetOwingCents,
    long InterestToDateCents,
    long PaidToDateCents,
    long PropertyCents,
    long SplitCents,
    long PortfolioCents,
    int? LvrBp);

/// <summary>
/// Each projection sampled at the start, the last repayment of every calendar month, and the end.
/// <see cref="WithoutRecycling"/> is there only with recycling on; <see cref="HoldingBack"/> only when the finder holds an
/// amount back from recycling.
/// </summary>
public sealed record LoanSimulationSeries(
    IReadOnlyList<LoanSimulationPoint> Minimum,
    IReadOnlyList<LoanSimulationPoint> Strategy,
    IReadOnlyList<LoanSimulationPoint>? WithoutRecycling,
    IReadOnlyList<LoanSimulationPoint>? HoldingBack);

/// <summary>Milestones of your strategy, each the first repayment date it holds.</summary>
public sealed record LoanSimulationMilestones(
    DateOnly? EffectivelyPaidOff,
    DateOnly? PaidOff,
    DateOnly? Below75,
    DateOnly? Below50,
    DateOnly? Below25,
    DateOnly? OffsetHalf,
    long TotalRepaidCents,
    int InterestShareBp);

/// <summary>One financial year ending 30 June (<paramref name="Fy"/> is the year it ends in), your strategy.</summary>
public sealed record LoanSimulationYear(
    int Fy,
    long RepaidCents,
    long InterestCents,
    long PrincipalCents,
    long ClosingCents,
    long OffsetCents,
    long NetOwingCents,
    long PropertyCents,
    int? LvrBp,
    long SplitCents,
    long PortfolioCents);

/// <summary>The property on one date: equity is value less the home loan and the split.</summary>
public sealed record LoanSimulationPropertyAt(DateOnly Date, long ValueCents, int LvrBp, long EquityCents);

/// <summary>The property card, from your strategy. Usable equity is at 80% LVR.</summary>
public sealed record LoanSimulationPropertyResult(
    LoanSimulationPropertyAt Today,
    LoanSimulationPropertyAt In5Years,
    LoanSimulationPropertyAt AtPayoff,
    long UsableTodayCents,
    long UsableIn5YearsCents);

/// <summary>The borrowing headroom on one date, never below zero.</summary>
public sealed record LoanSimulationHeadroomPoint(DateOnly Date, long HeadroomCents);

/// <summary>The borrowing headroom finder.</summary>
public sealed record LoanSimulationHeadroomResult(
    DateOnly? FitsOn,
    LoanSimulationDuration? FitsIn,
    long? HeadroomThenCents,
    int? LvrAfterBp,
    long BestCents,
    DateOnly BestOn,
    DateOnly? ByDate,
    long? ByDateCents,
    long? ByDateValueCents,
    long? ByDateDebtCents,
    int? ByDateLvrBp,
    IReadOnlyList<LoanSimulationHeadroomPoint> Series);

/// <summary>Selling the portfolio to clear every debt.</summary>
public sealed record LoanSimulationSellDown(
    DateOnly Date,
    LoanSimulationDuration In,
    long PortfolioCents,
    long CgtCents,
    long SplitCents,
    long NetHomeLoanCents,
    DateOnly ComparedWith,
    LoanSimulationSellDownChange Change);

/// <summary>Debt recycling against your strategy without it.</summary>
public sealed record LoanSimulationRecyclingResult(
    DateOnly? PaidOffWithout,
    LoanSimulationPaidOffChange PaidOffChange,
    long PortfolioCents,
    long RecycledCents,
    long IncomeCents,
    long SplitCents,
    long SplitInterestCents,
    long RefundsCents,
    long TaxPaidCents,
    long OutOfPocketCents,
    long NetPositionVsWithoutCents,
    LoanSimulationSellDown? SellDown);

/// <summary>A dated input on or before the start, left out of the sums. Kind is <c>lumpSum</c>, <c>redraw</c> or <c>rateChange</c>.</summary>
public sealed record LoanSimulationIgnored(string Kind, DateOnly Date);

/// <summary>Everything a run answers (SPEC 4.27 "What a run answers").</summary>
public sealed record LoanSimulationResult(
    LoanSimulationTerm Term,
    LoanSimulationTiles Tiles,
    LoanSimulationSeries Series,
    LoanSimulationMilestones Milestones,
    IReadOnlyList<LoanSimulationYear> Years,
    LoanSimulationPropertyResult? Property,
    LoanSimulationHeadroomResult? Headroom,
    LoanSimulationRecyclingResult? Recycling,
    IReadOnlyList<LoanSimulationIgnored> Ignored);
