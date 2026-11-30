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
    /// Each category's need for figures compared with the requested month's balances (the Year Now figure, due dates,
    /// Runway cells): a bill's occurrences settled as at the end of the requested month (SPEC 4.15).
    /// </summary>
    public IReadOnlyDictionary<Guid, Need> Needs { get; private init; } = null!;

    /// <summary>
    /// Each category's need for the requested month's own figure (Needed for the month, Underfunded, the Week and
    /// Fortnight Now figures): a bill's occurrences settled when the month began, so nothing done during the month
    /// moves it (SPEC 2.2).
    /// </summary>
    public IReadOnlyDictionary<Guid, Need> MonthFigureNeeds { get; private init; } = null!;

    public FundedAheadRun OverallFundedAhead { get; private init; }

    /// <summary>Weeks funded ahead from today per leaf category with a need.</summary>
    public IReadOnlyDictionary<Guid, int> FundedWeeks { get; private init; } = null!;

    /// <summary>How many months before the one viewed the funding averages look at.</summary>
    public const int AverageMonths = 3;

    /// <summary>
    /// The engine's rows for the months just before the one requested, latest first: up to
    /// <see cref="AverageMonths"/> of them and none before the budget's first month. For the quick funding options.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<Guid, E.CategoryMonth>> EarlierMonths { get; private init; } = null!;

    /// <summary>Every leaf category: normal leaves, line items and payment categories.</summary>
    public IReadOnlyList<Guid> Leaves { get; private init; } = null!;

    public DayOfWeek Weekday => Snapshot.Weekday;

    public static BudgetComputation Run(BudgetSnapshot snapshot, YearMonth month)
    {
        var current = snapshot.CurrentMonth;
        var earlierCount = FirstMonth(snapshot) is { } first ? Math.Clamp(month - first, 0, AverageMonths) : 0;
        var earlier = Enumerable.Range(1, earlierCount).Select(i => month.AddMonths(-i)).ToList();
        var result = Calculate(snapshot, month, earlier.Count > 0 ? earlier[^1] : month);

        var monthResult = result.Month(month);
        var currentResult = result.Month(current);
        var leaves = snapshot.Categories.Where(c => snapshot.IsLeaf(c.Id)).Select(c => c.Id).ToList();

        // Funded ahead is about today: today's month balances, and bills settled as at that month's last day, since
        // its balances include every row dated in it (SPEC 2.6, 4.15). Whatever month is being viewed.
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
            EarlierMonths = earlier
                .Select(m => (IReadOnlyDictionary<Guid, E.CategoryMonth>)result.Month(m).Categories.ToDictionary(r => r.CategoryId))
                .ToList(),
        };
    }

    /// <summary>The month of the earliest transaction or allocation, or null for an empty budget.</summary>
    private static YearMonth? FirstMonth(BudgetSnapshot snapshot)
    {
        YearMonth? first = null;
        foreach (var month in snapshot.Transactions.Select(t => YearMonth.From(t.Date)).Concat(snapshot.Allocations.Select(a => YearMonth.FromKey(a.Month))))
            if (first is not { } known || month < known) first = month;
        return first;
    }

    /// <summary>The engine's Unallocated for the month and for today's month, from the budget calculation alone.</summary>
    public static (Money InMonth, Money InCurrentMonth) Unallocated(BudgetSnapshot snapshot, YearMonth month)
    {
        var result = Calculate(snapshot, month, month);
        return (result.Month(month).Unallocated, result.Month(snapshot.CurrentMonth).Unallocated);
    }

    /// <summary>
    /// Runs the engine over the requested month and today's month (and everything between), starting from
    /// <paramref name="earliest"/> when that is before both.
    /// </summary>
    private static E.BudgetResult Calculate(BudgetSnapshot snapshot, YearMonth month, YearMonth earliest)
    {
        var current = snapshot.CurrentMonth;
        var from = month < current ? month : current;
        try
        {
            return E.BudgetCalculator.Calculate(snapshot.ToEngineInputs(), earliest < from ? earliest : from, month > current ? month : current);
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
