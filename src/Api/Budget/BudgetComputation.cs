using Budgeting.Api.Accounts;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Budget;

/// <summary>
/// One run of the engine for a requested month: the budget calculation, each category's need as it stood at
/// that month's end, and funded ahead for today. Gathers and calls; every figure comes from the engine.
/// </summary>
public sealed class BudgetComputation
{
    private BudgetComputation(BudgetSnapshot snapshot, YearMonth month) => (Snapshot, Month) = (snapshot, month);

    public BudgetSnapshot Snapshot { get; }
    public YearMonth Month { get; }
    public E.BudgetMonth MonthResult { get; private init; } = null!;
    public E.BudgetMonth CurrentResult { get; private init; } = null!;

    /// <summary>The requested month's figures per category (leaves, payment categories, Uncategorised).</summary>
    public IReadOnlyDictionary<Guid, E.CategoryMonth> Rows { get; private init; } = null!;

    /// <summary>
    /// Each category's need for what is still to come in the requested month (Week, Fortnight and Year Now figures,
    /// due dates, runway): bills paid through as at the end of the requested month.
    /// </summary>
    public IReadOnlyDictionary<Guid, Need> Needs { get; private init; } = null!;

    /// <summary>
    /// Each category's need for the requested month's own figure (Needed for the month, Underfunded): bills paid
    /// through as they stood when the month began, so nothing done during the month moves it (SPEC 2.2).
    /// </summary>
    public IReadOnlyDictionary<Guid, Need> MonthFigureNeeds { get; private init; } = null!;

    public FundedAheadRun OverallFundedAhead { get; private init; }

    /// <summary>Weeks funded ahead from today per leaf category with a need.</summary>
    public IReadOnlyDictionary<Guid, int> FundedWeeks { get; private init; } = null!;

    /// <summary>Every leaf category: normal leaves, line items and payment categories.</summary>
    public IReadOnlyList<Guid> Leaves { get; private init; } = null!;

    public DayOfWeek Weekday => Snapshot.Weekday;

    public static BudgetComputation Run(BudgetSnapshot snapshot, YearMonth month)
    {
        var current = snapshot.CurrentMonth;
        var result = Calculate(snapshot, month);

        var monthResult = result.Month(month);
        var currentResult = result.Month(current);
        var leaves = snapshot.Categories.Where(c => snapshot.IsLeaf(c.Id)).Select(c => c.Id).ToList();

        // Funded ahead is about today: today's month balances and needs, whatever month is being viewed (SPEC 2.6).
        var currentRows = currentResult.Categories.ToDictionary(r => r.CategoryId);
        var currentNeeds = snapshot.NeedsAsAt(current.Last);
        var funded = FundedAhead.Calculate(
            snapshot.Today,
            snapshot.Weekday,
            leaves.Select(id => new FundedAheadCategory(Available(currentRows, id), currentNeeds.GetValueOrDefault(id))).ToList(),
            currentResult.Unallocated + currentResult.FutureDraw);
        var fundedWeeks = new Dictionary<Guid, int>();
        for (var i = 0; i < leaves.Count; i++)
            if (funded.PerCategory[i] is { } run) fundedWeeks[leaves[i]] = run.Weeks;

        return new BudgetComputation(snapshot, month)
        {
            MonthResult = monthResult,
            CurrentResult = currentResult,
            Rows = monthResult.Categories.ToDictionary(r => r.CategoryId),
            Needs = month == current ? currentNeeds : snapshot.NeedsAsAt(month.Last),
            MonthFigureNeeds = snapshot.NeedsForMonthFigure(month),
            OverallFundedAhead = funded.Overall,
            FundedWeeks = fundedWeeks,
            Leaves = leaves,
        };
    }

    /// <summary>The engine's Unallocated for the month and for today's month, from the budget calculation alone.</summary>
    public static (Money InMonth, Money InCurrentMonth) Unallocated(BudgetSnapshot snapshot, YearMonth month)
    {
        var result = Calculate(snapshot, month);
        return (result.Month(month).Unallocated, result.Month(snapshot.CurrentMonth).Unallocated);
    }

    /// <summary>Runs the engine over the requested month and today's month (and everything between).</summary>
    private static E.BudgetResult Calculate(BudgetSnapshot snapshot, YearMonth month)
    {
        var current = snapshot.CurrentMonth;
        try
        {
            return E.BudgetCalculator.Calculate(snapshot.ToEngineInputs(), month < current ? month : current, month > current ? month : current);
        }
        catch (ArgumentException e)
        {
            throw ApiProblem.Conflict($"The budget could not be worked out from the stored data: {e.Message}");
        }
    }

    /// <summary>The month's engine row for a category, or zeros for one the engine does not report.</summary>
    public E.CategoryMonth Row(Guid categoryId) => Rows.GetValueOrDefault(categoryId) ?? E.CategoryMonth.Empty(categoryId);

    private static Money Available(IReadOnlyDictionary<Guid, E.CategoryMonth> rows, Guid id) =>
        rows.TryGetValue(id, out var row) ? row.Available : Money.Zero;
}
