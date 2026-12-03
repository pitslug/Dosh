using Budgeting.Api.Accounts;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Budget;

/// <summary>
/// One run of the engine for a requested month: the budget calculation, each need's history from that run, covering
/// money, and funded ahead for today. Gathers and calls; every figure comes from the engine.
/// </summary>
public sealed class BudgetComputation
{
    private readonly Dictionary<Guid, NeedHistory> _histories = new();
    private E.BudgetResult _result = null!;
    private YearMonth? _firstDataMonth;
    private YearMonth? _lastDataMonth;

    private BudgetComputation(BudgetSnapshot snapshot, YearMonth month) => (Snapshot, Month) = (snapshot, month);

    public BudgetSnapshot Snapshot { get; }
    public YearMonth Month { get; }
    public E.BudgetMonth MonthResult { get; private init; } = null!;
    public E.BudgetMonth CurrentResult { get; private init; } = null!;

    /// <summary>The requested month's figures per category (leaves, payment categories, Uncategorised).</summary>
    public IReadOnlyDictionary<Guid, E.CategoryMonth> Rows { get; private init; } = null!;

    /// <summary>Today's month's figures per category.</summary>
    public IReadOnlyDictionary<Guid, E.CategoryMonth> CurrentRows { get; private init; } = null!;

    /// <summary>Each category's need, built once with today as <c>dueFrom</c> (SPEC 2.2).</summary>
    public IReadOnlyDictionary<Guid, Need> Needs => Snapshot.Needs;

    public FundedAheadRun OverallFundedAhead { get; private set; }

    /// <summary>Weeks funded ahead from today per leaf category with a need.</summary>
    public IReadOnlyDictionary<Guid, int> FundedWeeks { get; private set; } = null!;

    /// <summary>How many months before the one viewed the funding averages look at.</summary>
    public const int AverageMonths = 3;

    /// <summary>How many days after today the coming-up strip reaches; that last day is included.</summary>
    public const int ComingUpDays = 21;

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
        var first = FirstMonth(snapshot);
        // The averages count months from the budget's own first month: a tracking row is outside the budget.
        var earlierCount = FirstBudgetMonth(snapshot) is { } known ? Math.Clamp(month - known, 0, AverageMonths) : 0;
        var earlier = Enumerable.Range(1, earlierCount).Select(i => month.AddMonths(-i)).ToList();
        var (from, to) = RunRange(snapshot, month, first, earlier.Count > 0 ? earlier[^1] : month);
        var result = Calculate(snapshot, from, to);

        var monthResult = result.Month(month);
        var currentResult = result.Month(current);
        var leaves = snapshot.Categories.Where(c => snapshot.IsLeaf(c.Id)).Select(c => c.Id).ToList();
        var currentRows = currentResult.Categories.ToDictionary(r => r.CategoryId);

        var computation = new BudgetComputation(snapshot, month)
        {
            MonthResult = monthResult,
            CurrentResult = currentResult,
            Rows = monthResult.Categories.ToDictionary(r => r.CategoryId),
            CurrentRows = currentRows,
            Leaves = leaves,
            EarlierMonths = earlier
                .Select(m => (IReadOnlyDictionary<Guid, E.CategoryMonth>)result.Month(m).Categories.ToDictionary(r => r.CategoryId))
                .ToList(),
            _result = result,
            _firstDataMonth = first,
            _lastDataMonth = LastMonth(snapshot),
        };

        // Funded ahead is about today: covering money and needs as they stand now, whatever month is viewed (SPEC 2.6).
        var funded = FundedAhead.Calculate(
            snapshot.Today,
            snapshot.Weekday,
            leaves.Select(id => new FundedAheadCategory(computation.Covering(id), snapshot.Needs.GetValueOrDefault(id))).ToList(),
            currentResult.Unallocated + currentResult.FutureDraw);
        var fundedWeeks = new Dictionary<Guid, int>();
        for (var i = 0; i < leaves.Count; i++)
            if (funded.PerCategory[i] is { } run) fundedWeeks[leaves[i]] = run.Weeks;
        computation.OverallFundedAhead = funded.Overall;
        computation.FundedWeeks = fundedWeeks;
        return computation;
    }

    /// <summary>
    /// The months the engine runs over (SPEC 2.2): from the earliest of the viewed month, today's month, the funding
    /// averages' first month and the cycle start of every need by a date in the viewed month and today's month, but never
    /// before the budget's first data month; to the latest of the viewed month, today's month, the strip's last month and
    /// the last month with data.
    /// </summary>
    private static (YearMonth From, YearMonth To) RunRange(BudgetSnapshot snapshot, YearMonth month, YearMonth? first, YearMonth averagesFrom)
    {
        var current = snapshot.CurrentMonth;
        var from = Earliest(Earliest(month, current), averagesFrom);
        if (first is { } dataStart)
        {
            foreach (var need in snapshot.Needs.Values.OfType<BillNeed>())
                foreach (var m in new[] { month, current })
                    if (need.CycleFor(m) is { } cycle && cycle.Start < from)
                        from = cycle.Start < dataStart ? Earliest(from, dataStart) : cycle.Start;
        }
        var stripEnd = YearMonth.From(snapshot.Today.AddDays(ComingUpDays));
        var to = Latest(Latest(month, current), stripEnd);
        // Every category's spare money and the monthly buffer's release cap read each month from the viewed one to the
        // last with data (LowestAvailableFromMonth). The calculator always works over all data months, so returning more
        // of them changes no figure.
        if (LastMonth(snapshot) is { } last) to = Latest(to, last);
        return (from, to);
    }

    private static YearMonth Earliest(YearMonth a, YearMonth b) => a < b ? a : b;
    private static YearMonth Latest(YearMonth a, YearMonth b) => a > b ? a : b;

    /// <summary>
    /// The date the Week, Fortnight and Year figures, and funding a period, are about: today when the viewed month holds
    /// today, otherwise the month's first day.
    /// </summary>
    public DateOnly Reference => Month.Contains(Snapshot.Today) ? Snapshot.Today : Month.First;

    /// <summary>
    /// What "Fund this week / fortnight / month" adds to each month at the scale (SPEC 2.3, "Funding a period"): only the
    /// months it adds to, the viewed month first. None for a category with no need. The read's figure and the write both
    /// come from here, so the write never takes a figure from the client.
    /// </summary>
    public IReadOnlyList<PeriodPart> PeriodParts(Guid categoryId, Scale scale, FundTarget to = FundTarget.Needed)
    {
        if (Needs.GetValueOrDefault(categoryId) is not { } need) return [];
        var through = ScaleMaths.FundedThrough(scale, Reference);
        var parts = to == FundTarget.Plan
            ? PeriodFunding.PlanThrough(need, History(categoryId), Month, through, Weekday)
            : PeriodFunding.Through(need, History(categoryId), Month, through, Weekday);
        return parts.Where(p => !p.Add.IsZero).ToList();
    }

    /// <summary>The category's carry-over and allocations from this run, for its need (SPEC 2.2).</summary>
    public NeedHistory History(Guid categoryId)
    {
        if (!_histories.TryGetValue(categoryId, out var history))
            _histories[categoryId] = history = NeedHistory.From(_result, categoryId, _firstDataMonth);
        return history;
    }

    /// <summary>
    /// The category's covering money (SPEC 2.2) for funded ahead and today's Runway: for a need by a date, what has been
    /// assigned towards its current cycle less what fell due in it before today; otherwise its positive Available now.
    /// </summary>
    public Money Covering(Guid categoryId)
    {
        var available = CurrentRow(categoryId).Available;
        return Needs.GetValueOrDefault(categoryId) is BillNeed bill ? bill.CoveringMoney(History(categoryId), available) : available.ClampToZero();
    }

    /// <summary>
    /// The money that judges one strip date (SPEC 2.2): covering money plus the allocations already made from the month
    /// after today's up to that date's month. Only for the coming-up strip's <c>covered</c>, for a date inside the strip.
    /// </summary>
    public Money StripCovering(Guid categoryId, BillNeed bill, DateOnly date) =>
        bill.CoveringMoney(History(categoryId), CurrentRow(categoryId).Available, date);

    private Dictionary<Guid, Money>? _lowestAvailable;

    /// <summary>
    /// The lowest Available the category has from the viewed month through the end of the run, which reaches the last month
    /// with data; after the last data month nothing changes, so no later month is lower. Worked out for every category in
    /// one pass over the run, the first time any is asked for.
    /// </summary>
    public Money LowestAvailableFromMonth(Guid categoryId)
    {
        if (_lowestAvailable is null)
        {
            var lowest = Rows.ToDictionary(r => r.Key, r => r.Value.Available);
            foreach (var m in _result.Months.Where(m => m.Month > Month))
                foreach (var row in m.Categories)
                    lowest[row.CategoryId] = lowest.TryGetValue(row.CategoryId, out var known) && known <= row.Available ? known : row.Available;
            _lowestAvailable = lowest;
        }
        return _lowestAvailable.TryGetValue(categoryId, out var value) ? value : Money.Zero;
    }

    /// <summary>
    /// What the category can return to Unallocated in the viewed month without leaving any later month short (owner,
    /// 3 December 2026; SPEC 4.9, "Hiding a category"): its lowest Available from the viewed month through the end of the
    /// run, which reaches the later of the last month with data and today's month, never below zero. The same cap as the
    /// monthly buffer's release, from <see cref="LowestAvailableFromMonth"/>; there is no second rule.
    /// </summary>
    public Money Returnable(Guid categoryId) => LowestAvailableFromMonth(categoryId).ClampToZero();

    /// <summary>
    /// The lowest Unallocated of every month from the viewed month to today's month, both included, whichever comes first
    /// (owner, 3 December 2026; SPEC 4.6). The run covers both, and every month between, so none is missed.
    /// </summary>
    public Money LowestUnallocatedToToday()
    {
        var (from, to) = Month <= Snapshot.CurrentMonth ? (Month, Snapshot.CurrentMonth) : (Snapshot.CurrentMonth, Month);
        var lowest = MonthResult.Unallocated;
        foreach (var m in _result.Months)
            if (m.Month >= from && m.Month <= to && m.Unallocated < lowest) lowest = m.Unallocated;
        return lowest;
    }

    private HashSet<Guid>? _sources;

    /// <summary>
    /// What fund underfunded may take from the category for others in the viewed month (SPEC 2.2, "Spare"; engine
    /// <see cref="Engine.Needs.Spare"/>). Only a shown leaf of an ordinary kind is a source; a card's or loan's payment
    /// category, a hidden leaf (or a line item of a hidden category) and anything that is not a leaf have none.
    /// </summary>
    public Money Spare(Guid categoryId)
    {
        _sources ??= BudgetOrder.Leaves(Snapshot)
            .Where(l => !l.Hidden && l.Leaf.Kind == Categories.CategoryKind.Normal)
            .Select(l => l.Leaf.Id).ToHashSet();
        if (!_sources.Contains(categoryId)) return Money.Zero;
        var need = Needs.GetValueOrDefault(categoryId);
        // The later months it checks run to the last month with data or today's month, whichever is later (owner, 3 December
        // 2026: no later month may go short, and today's month is the one on screen even with no data in it). The engine run
        // always reaches both (RunRange).
        var through = _lastDataMonth is { } last && last > Snapshot.CurrentMonth ? last : Snapshot.CurrentMonth;
        return Engine.Needs.Spare.For(need, Month, Weekday, need is null ? null : History(categoryId), Row(categoryId).Allocated,
            LowestAvailableFromMonth(categoryId), through);
    }

    /// <summary>The month of the latest transaction or allocation, or null for an empty budget.</summary>
    private static YearMonth? LastMonth(BudgetSnapshot snapshot)
    {
        YearMonth? last = null;
        foreach (var month in snapshot.Transactions.Select(t => YearMonth.From(t.Date)).Concat(snapshot.Allocations.Select(a => YearMonth.FromKey(a.Month))))
            if (last is not { } known || month > known) last = month;
        return last;
    }

    /// <summary>The month of the earliest transaction or allocation, or null for an empty budget.</summary>
    private static YearMonth? FirstMonth(BudgetSnapshot snapshot)
    {
        YearMonth? first = null;
        foreach (var month in snapshot.Transactions.Select(t => YearMonth.From(t.Date)).Concat(snapshot.Allocations.Select(a => YearMonth.FromKey(a.Month))))
            if (first is not { } known || month < known) first = month;
        return first;
    }

    /// <summary>
    /// The month of the earliest allocation or transaction on an account that is not tracking, or null if there is none: the
    /// budget's own first month, from which the funding averages count. A tracking row is outside the budget, so an older
    /// one adds no empty months to them.
    /// </summary>
    private static YearMonth? FirstBudgetMonth(BudgetSnapshot snapshot)
    {
        var tracking = snapshot.Accounts.Where(a => a.Group == Accounts.AccountGroup.Tracking).Select(a => a.Id).ToHashSet();
        YearMonth? first = null;
        foreach (var month in snapshot.Transactions.Where(t => !tracking.Contains(t.AccountId)).Select(t => YearMonth.From(t.Date))
                     .Concat(snapshot.Allocations.Select(a => YearMonth.FromKey(a.Month))))
            if (first is not { } known || month < known) first = month;
        return first;
    }

    /// <summary>Each category's first non-zero Available from today's month to the last month with data (see <see cref="MoneyAhead"/>).</summary>
    public static MoneyAhead CalculateMoneyAhead(BudgetSnapshot snapshot)
    {
        var current = snapshot.CurrentMonth;
        var last = current;
        foreach (var month in snapshot.Transactions.Select(t => YearMonth.From(t.Date)).Concat(snapshot.Allocations.Select(a => YearMonth.FromKey(a.Month))))
            if (month > last) last = month;
        var result = Calculate(snapshot, current, last);
        var firstHeld = new Dictionary<Guid, (YearMonth, long)>();
        for (var m = current; m <= last; m = m.AddMonths(1))
            foreach (var row in result.Month(m).Categories)
                if (row.Available.Cents != 0) firstHeld.TryAdd(row.CategoryId, (m, row.Available.Cents));
        return new MoneyAhead(firstHeld, current);
    }

    /// <summary>Runs the engine over the months from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static E.BudgetResult Calculate(BudgetSnapshot snapshot, YearMonth from, YearMonth to)
    {
        try
        {
            return E.BudgetCalculator.Calculate(snapshot.ToEngineInputs(), from, to);
        }
        catch (ArgumentException e)
        {
            throw ApiProblem.Conflict($"The budget could not be worked out from the stored data: {e.Message}");
        }
    }

    /// <summary>The month's engine row for a category, or zeros for one the engine does not report.</summary>
    public E.CategoryMonth Row(Guid categoryId) => Rows.GetValueOrDefault(categoryId) ?? E.CategoryMonth.Empty(categoryId);

    /// <summary>Today's month's engine row for a category, or zeros for one the engine does not report.</summary>
    public E.CategoryMonth CurrentRow(Guid categoryId) => CurrentRows.GetValueOrDefault(categoryId) ?? E.CategoryMonth.Empty(categoryId);
}
