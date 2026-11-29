using Budgeting.Api.Categories;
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
    BudgetStatus Status);

/// <summary>
/// A category's bill: its next due occurrence as of today, and the latest occurrence paid as it stood at the end of
/// the month viewed (null if nothing was paid by then), matching the paid-through date behind the month's need.
/// </summary>
public sealed record BillView(Guid ScheduledItemId, long AmountCents, DateOnly? NextDue, DateOnly? PaidThrough);

public sealed record BudgetCategoryView(
    Guid Id,
    string Name,
    CategoryKind Kind,
    bool IsHidden,
    CategoryPriority Priority,
    NeedView? Need,
    DateOnly? DueDate,
    BillView? Bill,
    FiguresView Figures,
    IReadOnlyList<BudgetCategoryView> Items);

public sealed record BudgetGroupView(Guid Id, string Name, FiguresView Totals, IReadOnlyList<BudgetCategoryView> Categories);

public sealed record FundedAheadView(int Weeks, DateOnly Until);

public sealed record PayView(Guid ScheduledItemId, string Name, long AmountCents, DateOnly? NextDate);

public sealed record WeeksToPayView(string Name, DateOnly Date, int Weeks);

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
    IReadOnlyList<BudgetGroupView> Groups);

public sealed record AllocationInput(long? AllocatedCents);

public sealed record FundUnderfundedInput(List<Guid>? CategoryIds);

public sealed record FundedCategory(Guid CategoryId, long AmountCents);

/// <summary>What fund underfunded did. <c>LeftShort</c> lists every category it could not fund in full, with the amount still missing.</summary>
public sealed record FundUnderfundedResult(long AllocatedCents, IReadOnlyList<FundedCategory> Funded, IReadOnlyList<FundedCategory> LeftShort, BudgetMonthView Month);

public sealed record RunwayPeriod(DateOnly Start, DateOnly End, string Label, long PayCents);

public sealed record RunwayCell(long NeededCents, bool Funded, bool HasBill);

public sealed record RunwayRow(Guid CategoryId, string Name, long AvailableCents, IReadOnlyList<RunwayCell> Cells);

public sealed record RunwayView(IReadOnlyList<RunwayPeriod> Periods, IReadOnlyList<RunwayRow> Rows, DateOnly FundedUntil);

public sealed record CategoryTransactionView(Guid Id, DateOnly Date, string? PayeeName, long AmountCents, Guid AccountId);
