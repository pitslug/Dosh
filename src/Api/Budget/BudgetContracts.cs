using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Budget;

public enum BudgetMode { Now, Plan }

public enum BudgetStatus { Covered, Short, Overspent }

/// <summary>
/// F of SPEC 4.6. <c>neededCents</c> (Now) and <c>planCents</c> (Plan) are at the requested scale.
/// <c>monthNeededCents</c>, <c>underfundedCents</c>, <c>allocatedCents</c>, <c>activityCents</c>, <c>availableCents</c>,
/// <c>cashOverspentCents</c> and <c>creditOverspentCents</c> are always the real month figures, whatever the scale.
/// </summary>
public sealed record FiguresView(
    long NeededCents,
    long MonthNeededCents,
    long PlanCents,
    long AllocatedCents,
    long ActivityCents,
    long AvailableCents,
    long UnderfundedCents,
    long CashOverspentCents,
    long CreditOverspentCents,
    int? FundedWeeks,
    BudgetStatus Status)
{
    /// <summary>
    /// What the category would be underfunded by in the month were it not snoozed (SPEC 4.47): zero when it is not snoozed or asks
    /// for nothing. A category or group adds up what is shown in it, as every figure here does.
    /// </summary>
    public long SnoozedCents { get; init; }
}

/// <summary>
/// A category's need by a date (SPEC 4.9). <c>NextDue</c> is its first date on or after today. The rest describe the
/// viewed month's cycle (SPEC 2.2), all null when the month is in no cycle: <c>DueDate</c> (when the viewed month is
/// today's, the first of the cycle's dates on or after today), <c>DueCount</c> (its dates in the due month),
/// <c>TargetCents</c> (T), <c>AssignedCents</c> (Assigned: a display figure only) and <c>MonthsLeft</c>.
/// </summary>
public sealed record BillView(
    Guid ScheduledItemId,
    long AmountCents,
    DateOnly? NextDue,
    DateOnly? DueDate,
    int? DueCount,
    long? TargetCents,
    long? AssignedCents,
    int? MonthsLeft);

/// <summary>
/// What each quick way of funding a leaf category would set its allocation to in the month viewed (brief 5.4).
/// <c>ToNeededCents</c> covers the month's Needed, counting the surplus carried in (allocated + underfunded). <c>OverfundedCents</c> is how far the allocation is above the
/// month's Needed (zero for a category with no need), and <c>TrimToCents</c> the allocation "Trim back to this month's Needed"
/// sets (allocated less <c>OverfundedCents</c>; null with no need, which has nothing to trim back to). <c>TakeBackCents</c> is
/// what "Take back what is left" takes (the smaller of Available and the allocation, never below zero, so money carried in
/// stays) and <c>TakeBackToCents</c> the allocation it sets (allocated less <c>TakeBackCents</c>). The client works none of
/// them out. The last-month and average figures look at up to
/// <c>AverageMonths</c> months before the month viewed, never earlier than the budget's first month; they are null
/// when there is no earlier month. Spent is money out of the category, never negative. <c>ToCoverShortfallCents</c>
/// (Fund shortfall) adds the larger of the month's underfunded figure and the overspend, so afterwards the month's
/// need is met and Available is not below zero; it equals the allocation when there is neither.
/// <c>PeriodAddCents</c> is what "Fund this week / fortnight / month" would add at the read's scale (SPEC 2.3, "Funding
/// a period"), and <c>PeriodParts</c> the months it adds to, each more than zero, the viewed month first; it is applied
/// only with <c>POST /budget/{month}/fund-period</c>, never with the PUT. <c>PlanAddCents</c> and <c>PlanParts</c> are the
/// same for Fund to Plan (<c>to: plan</c>): the share through the period of the Plan month figure for funding (for a weekly
/// or fortnightly need the Plan rounded up to the cent, 108.34 where 108.33 is shown; owner, 3 December 2026), never capped by Needed and reduced
/// only by money held beyond the whole month's Need (the Plan less that surplus, as a whole when below zero); for a need
/// by a date they equal the Needed pair. <c>SpareCents</c> is what fund underfunded may take from the category for others
/// (SPEC 2.2, "Spare"; <c>fromCategoryId</c>, 4.6): zero for a category that is not a source. <c>PlanFundCents</c> is
/// the Plan month figure for funding (<c>PeriodFunding.PlanMonthForFunding</c>: for a weekly or fortnightly need the
/// Plan rounded up, 108.34 where <c>planCents</c> shows 108.33; for any other need its Plan; zero for the monthly buffer and
/// with no need), the month figure Fund to Plan funds to for a weekly, fortnightly or monthly need (owner, 3 December 2026).
/// For a need by a date Fund to Plan is Fund to Needed (<c>PeriodFunding.PlanThrough</c>), so there it is only the Plan
/// figure, not what Fund to Plan funds to. The panel always draws a Plan box: for a weekly or fortnightly need it is a button
/// showing <c>PlanFundCents</c>; for any other need a plain box showing <c>planCents</c>, as the Plan column does.
/// <c>LaterAllocatedCents</c> is what
/// is allocated to the category in every month after the one viewed, added up (<c>BudgetComputation.LaterAllocated</c>):
/// hiding it sets each of those allocations to zero, so Hide's question names it (owner, 4 December 2026; SPEC 4.9). It is
/// signed: below zero, clearing the later months takes money from Unallocated. <c>HasLaterAllocations</c> is whether any
/// month after the one viewed holds an allocation, judged per row, so allocations adding up to zero still count.
/// </summary>
public sealed record FundingView(
    long ToNeededCents,
    long OverfundedCents,
    long? LastMonthAllocatedCents,
    long? LastMonthSpentCents,
    long? AverageAllocatedCents,
    long? AverageSpentCents,
    int AverageMonths,
    long ToCoverShortfallCents,
    long PeriodAddCents,
    IReadOnlyList<PeriodPartView> PeriodParts,
    long PlanAddCents,
    IReadOnlyList<PeriodPartView> PlanParts,
    long SpareCents,
    long PlanFundCents,
    long LaterAllocatedCents,
    bool HasLaterAllocations)
{
    /// <summary>The allocation "Trim back to this month's Needed" sets; null with no need.</summary>
    public long? TrimToCents { get; init; }

    /// <summary>What "Take back what is left" takes: the smaller of Available and the allocation, never below zero.</summary>
    public long TakeBackCents { get; init; }

    /// <summary>The allocation "Take back what is left" sets.</summary>
    public long TakeBackToCents { get; init; }

    /// <summary>
    /// "Put what's left here" (owner, 1 January 2027; docs/SPEC.md 4.46), offered to flexible savings alone, null for anything else:
    /// what it adds, all that Unallocated can give (<see cref="UnderfundedFunding.FromUnallocated"/>), zero with nothing left.
    /// </summary>
    public long? RestCents { get; init; }

    /// <summary>The allocation "Put what's left here" sets; null with <see cref="RestCents"/>.</summary>
    public long? RestToCents { get; init; }
}

/// <summary>What funding a period adds to one month: the month written yyyy-MM and an amount more than zero.</summary>
public sealed record PeriodPartView(string Month, long AddCents);

public sealed record BudgetCategoryView(
    Guid Id,
    string Name,
    CategoryKind Kind,
    bool IsHidden,
    CategoryPriority Priority,
    NeedView? Need,
    BillView? Bill,
    FiguresView Figures,
    FundingView? Funding,
    IReadOnlyList<BudgetCategoryView> Items);

/// <summary>
/// A group of the month. <c>SystemKind</c>: the card or loan payment group (never deleted), null for any other. What hiding the
/// whole group would do (owner, 4 December 2026; <see cref="GroupHide"/>, the write's own rule): <c>ReturnOnHideCents</c> is what
/// the viewed month's Available of its cleared leaves would return, <c>LaterAllocatedCents</c> what is allocated to them in
/// later months (signed) and <c>HasLaterAllocations</c> whether any later month holds an allocation for them (per allocation).
/// </summary>
public sealed record BudgetGroupView(Guid Id, string Name, FiguresView Totals, IReadOnlyList<BudgetCategoryView> Categories)
{
    public PaymentGroupKind? SystemKind { get; init; }
    public long ReturnOnHideCents { get; init; }
    public long LaterAllocatedCents { get; init; }
    public bool HasLaterAllocations { get; init; }
}

public sealed record FundedAheadView(int Weeks, DateOnly Until);

/// <summary>
/// Days of cash (docs/SPEC.md 4.30): cash held today over <c>DailySpendCents</c>, what was spent a day on average from
/// <c>FromDate</c> to <c>ToDate</c> (today), both included.
/// </summary>
public sealed record DaysOfCashView(long Days, long DailySpendCents, DateOnly FromDate, DateOnly ToDate);

public sealed record PayView(Guid ScheduledItemId, string Name, long AmountCents, DateOnly? NextDate);

public sealed record WeeksToPayView(string Name, DateOnly Date, int Weeks);

/// <summary>
/// One occurrence in the Board's coming-up strip, from today on (SPEC 4.9): money in positive, money out negative. A need
/// by a date is named after its category, <c>CategoryId</c> is that category, and <c>Covered</c> says whether what has
/// been assigned towards it covers this date; a pay keeps its own name, has no category and <c>Covered</c> null.
/// </summary>
public sealed record ComingUpView(ScheduledKind Kind, Guid ScheduledItemId, Guid? CategoryId, string Name, DateOnly Date, long AmountCents, bool? Covered);

public sealed record BudgetMonthView(
    string Month,
    Scale Scale,
    BudgetMode Mode,
    long UnallocatedCents,
    long IncomeCents,
    long FutureDrawCents,
    long CashOverspentCents,
    long UncategorisedCents,
    long PlanPayCents,
    long PlanCostsCents,
    FundedAheadView? FundedAhead,
    int WeeksInMonth,
    DayOfWeek WeekCountWeekday,
    WeeksToPayView? WeeksToPay,
    IReadOnlyList<PayView> Pays,
    IReadOnlyList<ComingUpView> ComingUp,
    IReadOnlyList<BudgetGroupView> Groups)
{
    /// <summary>The budget these figures belong to (docs/SPEC.md 4.10); a write takes its budget from here, never from the URL.</summary>
    public Guid BudgetId { get; init; }

    /// <summary>The undo step the allocation that returned this recorded (docs/SPEC.md 4.14); always null on a read.</summary>
    public Guid? UndoStepId { get; init; }

    /// <summary>The monthly buffer for the viewed month (docs/SPEC.md 4.9), or null when no category is nominated.</summary>
    public BufferView? Buffer { get; init; }

    /// <summary>Days of cash as at today, whatever month is viewed (docs/SPEC.md 4.30), or null when there is no figure.</summary>
    public DaysOfCashView? DaysOfCash { get; init; }

    /// <summary>Getting started's facts as at today, whatever month is viewed (docs/SPEC.md 4.38); set on every month answer.</summary>
    public GettingStartedView? GettingStarted { get; init; }

    /// <summary>The whole budget's panel (docs/SPEC.md 4.46); set on every month answer.</summary>
    public WholeBudgetView? WholeBudget { get; init; }

    /// <summary>The headline's Fund figures over visible leaves (docs/SPEC.md 4.6), from fund underfunded's own plan.</summary>
    public FundView Fund { get; init; } = new(0, 0);
}

/// <summary>
/// Fund underfunded for the viewed month over visible leaves (SPEC 4.6): <c>UnderfundedCents</c> is the total underfunded,
/// what <c>belowZero</c> would add; <c>FromUnallocatedCents</c> what the default press would add, from the lowest
/// Unallocated of every month from the viewed month to today's (owner, 3 December 2026). Both from <see cref="UnderfundedFunding"/>; the client works neither out.
/// </summary>
public sealed record FundView(long UnderfundedCents, long FromUnallocatedCents)
{
    /// <summary>Fund until next pay (SPEC 4.9): null unless the viewed month is today's and a pay is set up.</summary>
    public FundUntilPayView? UntilPay { get; init; }
}

/// <summary>
/// Fund until next pay over visible leaves (owner, 6 December 2026; SPEC 2.3, 4.6, 4.9): the soonest pay strictly after today,
/// its date, the last day funded (the day before it), what funding every leaf through that day adds (<c>belowZero</c>), and
/// what the default purse would add: the lowest Unallocated from the viewed month through the last day's month. Both from
/// <see cref="UnderfundedFunding"/>; the client works neither out.
/// </summary>
public sealed record FundUntilPayView(string PayName, DateOnly PayDate, DateOnly ThroughDate, long TotalCents, long FromUnallocatedCents);

/// <summary>
/// The monthly buffer for the viewed month (docs/SPEC.md 2.2, 4.9). <c>MonthCents</c> is BufferFor(m), signed: positive
/// in a short month, negative in a long one. <c>ReleaseCents</c> is what Release would take back now and
/// <c>ReleaseSetToCents</c> the allocation the client sends with the ordinary PUT to do it. <c>HoldsCents</c> is the
/// buffer's Available in the month. The outlook is 12 months from the viewed one; its first month is only what is still
/// to happen in it. When the nominated category is not in effect, <c>NotInEffect</c> says why, every figure is null and
/// the lists are empty. All integer cents; the client works nothing out.
/// </summary>
public sealed record BufferView(
    Guid CategoryId,
    bool InEffect,
    BufferNotInEffect? NotInEffect,
    long? MonthCents,
    IReadOnlyList<BufferPartView> Parts,
    long? ReleaseCents,
    long? ReleaseSetToCents,
    long? HoldsCents,
    IReadOnlyList<BufferOutlookView> Outlook,
    long? LowestCents,
    string? LowestMonth);

/// <summary>One weekly or fortnightly need's part in BufferFor: its Plan, its base month figure and the difference.</summary>
public sealed record BufferPartView(Guid CategoryId, long PlanCents, long BaseCents, long DifferenceCents);

/// <summary>One month of the buffer's outlook, the month written yyyy-MM.</summary>
public sealed record BufferOutlookView(string Month, long ChangeCents, long HoldsAfterCents, bool IsLong);

public sealed record AllocationInput(long? AllocatedCents);

/// <summary>Snoozes the category's need for the month, or ends the snooze (SPEC 4.47).</summary>
public sealed record SnoozeInput(bool? Snoozed);

/// <summary>
/// Fund underfunded (SPEC 4.6): <c>categoryIds</c> narrows it; <c>belowZero</c> (default false) funds every target in full
/// and lets Unallocated go below zero, by the person's choice; <c>fromCategoryId</c> (absent or null: Unallocated) takes the
/// money from that category's spare instead. <c>belowZero</c> with <c>fromCategoryId</c> is refused.
/// </summary>
public sealed record FundUnderfundedInput(List<Guid>? CategoryIds, bool? BelowZero = null, Guid? FromCategoryId = null);

/// <summary>
/// Fund until next pay (SPEC 4.6): <c>belowZero</c> funds everything and lets Unallocated go below zero; <c>fromCategoryId</c>
/// takes the money from that category's spare. Never both.
/// </summary>
public sealed record FundUntilPayInput(bool? BelowZero = null, Guid? FromCategoryId = null);

/// <summary>One month's add for one category from fund until next pay, the month written yyyy-MM.</summary>
public sealed record FundUntilPayPart(Guid CategoryId, string Month, long AddCents);

/// <summary>
/// What fund until next pay did (SPEC 4.6): the total added; the last day funded (null when no pay is set up); per category
/// what was funded and what is still missing, added up over the months; each month's add; the viewed month as the table
/// reads it; the undo step, null when nothing was added.
/// </summary>
public sealed record FundUntilPayResult(long AllocatedCents, DateOnly Through, IReadOnlyList<FundedCategory> Funded, IReadOnlyList<FundedCategory> LeftShort,
    IReadOnlyList<FundUntilPayPart> Parts, BudgetMonthView Month, Guid? UndoStepId);

/// <summary>
/// A move in one month (SPEC 4.6): a null side is Unallocated; never both, never the same category twice.
/// </summary>
public sealed record MoveInput(Guid? FromCategoryId, Guid? ToCategoryId, long? AmountCents);

/// <summary>Hide (SPEC 4.6): the category to clear out from the viewed month on and hide.</summary>
public sealed record HideInput(Guid? CategoryId);

/// <summary>
/// What a hide did (SPEC 4.6): the viewed month's Available it returned to Unallocated, the later months' allocations it set
/// to zero (added up, as they stood), the viewed month as GET reads it, and the undo step of the allocation changes, null when
/// it changed no allocation (a hide alone is not undone).
/// </summary>
public sealed record HideResult(long ReturnedCents, long LaterCents, BudgetMonthView Month, Guid? UndoStepId);

/// <summary>Hide a group (SPEC 4.6): the group whose shown categories to clear out from the viewed month on and hide.</summary>
public sealed record HideGroupInput(Guid? GroupId);

/// <summary>
/// What a group's hide did (SPEC 4.6): as <see cref="HideResult"/>, added up over every leaf it cleared, and how many categories
/// it hid.
/// </summary>
public sealed record HideGroupResult(long ReturnedCents, long LaterCents, int HiddenCount, BudgetMonthView Month, Guid? UndoStepId);

public sealed record FundedCategory(Guid CategoryId, long AmountCents);

/// <summary>What a period is funded to: the month's Needed (the default) or its Plan (SPEC 2.3).</summary>
public enum FundTarget { Needed, Plan }

/// <summary>
/// Fund a period (SPEC 4.6): the category and the scale of the read that showed the figure, as a word, and what to fund
/// to, <c>needed</c> when left out.
/// </summary>
public sealed record FundPeriodInput(Guid? CategoryId, string? Scale, FundTarget? To = null);

/// <summary>
/// What fund a period did: the total added, the months added to (none when there was nothing to add), the viewed month
/// as GET at the body's scale, and the undo step, null when nothing was added.
/// </summary>
public sealed record FundPeriodResult(long AllocatedCents, IReadOnlyList<PeriodPartView> Parts, BudgetMonthView Month, Guid? UndoStepId);

/// <summary>
/// What fund underfunded did. <c>LeftShort</c> lists every category it could not fund in full, with the amount still missing.
/// <c>SourceUnderfundedCents</c>, only with <c>fromCategoryId</c> (null otherwise): the source's own Underfunded in the month
/// as the write read it, zero when it is not short. The source is never a target, so when it is the only short category
/// nothing is funded and nothing is left short; this says why (docs/SPEC.md 4.6).
/// </summary>
public sealed record FundUnderfundedResult(long AllocatedCents, IReadOnlyList<FundedCategory> Funded, IReadOnlyList<FundedCategory> LeftShort, BudgetMonthView Month,
    Guid? UndoStepId = null, long? SourceUnderfundedCents = null);

/// <summary>A pay landing in a runway period: its amount times its occurrences in the period.</summary>
public sealed record RunwayPay(Guid ScheduledItemId, string Name, long AmountCents);

/// <summary>A runway column. <c>PayCents</c> is the total of <c>Pays</c>, which are ordered by first date in the period, then name.</summary>
public sealed record RunwayPeriod(DateOnly Start, DateOnly End, string Label, long PayCents, IReadOnlyList<RunwayPay> Pays);

public sealed record RunwayCell(long NeededCents, bool Funded, bool HasBill);

/// <summary>
/// A runway row. A row with <c>IsParent</c> is a category with line items; its cells are the sums of its line items'
/// rows, which follow it.
/// </summary>
public sealed record RunwayRow(Guid CategoryId, string Name, long AvailableCents, IReadOnlyList<RunwayCell> Cells, bool IsParent);

public sealed record RunwayView(IReadOnlyList<RunwayPeriod> Periods, IReadOnlyList<RunwayRow> Rows, DateOnly FundedUntil);

public sealed record CategoryTransactionView(Guid Id, Guid BudgetId, DateOnly Date, string? PayeeName, long AmountCents, Guid AccountId);
