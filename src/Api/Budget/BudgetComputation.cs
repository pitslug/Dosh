using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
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
    private IReadOnlyDictionary<Guid, NeedHistory>? _histories;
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

    /// <summary>
    /// How far Fund until next pay reaches (SPEC 2.3): a period whose last day falls more than this many months after today's
    /// month is no next pay, so the run and the funding never cover more than this many months beyond today's (each month
    /// funded wraps the need's history once). The fixtures keep the same figure (<c>UNTIL_PAY_MAX_MONTHS</c>).
    /// </summary>
    public const int UntilPayMaxMonths = 12;

    /// <summary>
    /// The period Fund until next pay funds (owner, 6 December 2026; SPEC 2.3): only when the viewed month is today's month,
    /// the soonest pay strictly after today (<see cref="ScheduledRules.NextPayAfter"/>) and the day before it; null otherwise.
    /// </summary>
    public UntilPayPeriod? UntilPay { get; private init; }

    public static BudgetComputation Run(BudgetSnapshot snapshot, YearMonth month)
    {
        var current = snapshot.CurrentMonth;
        // The inputs are built and every entry classified once, for the data months and the run (engine Prepare).
        var prepared = Prepare(snapshot);
        var (first, last) = prepared.DataMonths;
        // The averages count months from the budget's own first month. Only rows with a budget effect make data, so a
        // tracking row or loan interest is outside it and adds no empty months to them.
        var earlierCount = first is { } known ? Math.Clamp(month - known, 0, AverageMonths) : 0;
        var earlier = Enumerable.Range(1, earlierCount).Select(i => month.AddMonths(-i)).ToList();
        var untilPay = month == current && ScheduledRules.NextPayAfter(snapshot.ActivePays, snapshot.Today) is var (pay, payDate)
            && YearMonth.From(payDate.AddDays(-1)) - current <= UntilPayMaxMonths
            ? new UntilPayPeriod(pay.Name, payDate, payDate.AddDays(-1))
            : null;
        var (from, to) = RunRange(snapshot, month, first, last, earlier.Count > 0 ? earlier[^1] : month);
        // Fund until next pay reads every month up to the day before the pay, at most UntilPayMaxMonths after today's: the run
        // reaches it, so NeedHistory never throws for a month the funding reads (SPEC 2.3).
        if (untilPay is { } period) to = Latest(to, YearMonth.From(period.Through));
        var result = Calculate(prepared, from, to);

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
            _lastDataMonth = last,
            UntilPay = untilPay,
        };

        // Funded ahead is about today: covering money and needs as they stand now, whatever month is viewed (SPEC 2.6).
        var funded = FundedAhead.Calculate(
            snapshot.Today,
            snapshot.Weekday,
            leaves.Select(id => new FundedAheadCategory(computation.Covering(id), snapshot.IsGoal(id) ? null : snapshot.Needs.GetValueOrDefault(id))).ToList(),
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
    /// the last month with data. <see cref="Run"/> then extends it to the month of Fund until next pay's last day whenever
    /// that is offered (the viewed month is today's and a pay is set up).
    /// </summary>
    private static (YearMonth From, YearMonth To) RunRange(BudgetSnapshot snapshot, YearMonth month, YearMonth? first, YearMonth? last, YearMonth averagesFrom)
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
        if (last is { } lastData) to = Latest(to, lastData);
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

    /// <summary>
    /// What Fund until next pay adds to each month for the category (SPEC 2.3): exactly what Fund this week adds
    /// (<see cref="PeriodFunding.Through"/> to Needed from the viewed month), through the day before the next pay instead,
    /// only the months it adds to, earliest first, a snoozed month given nothing (SPEC 4.47). None with no next pay or no need, nor
    /// for flexible savings, whose need is a goal.
    /// </summary>
    public IReadOnlyList<PeriodPart> UntilPayParts(Guid categoryId)
    {
        if (UntilPay is not { } period || Snapshot.IsGoal(categoryId) || Needs.GetValueOrDefault(categoryId) is not { } need) return [];
        return PeriodFunding.Through(need, History(categoryId), Month, period.Through, Weekday, month => Snapshot.IsSnoozed(categoryId, month))
            .Where(p => !p.Add.IsZero).ToList();
    }

    /// <summary>
    /// The category's carry-over and allocations from this run, for its need (SPEC 2.2). Every category's history is built
    /// in one pass over the run the first time any is asked for, so no category searches every month of it.
    /// </summary>
    public NeedHistory History(Guid categoryId)
    {
        _histories ??= NeedHistory.AllFrom(_result, _firstDataMonth);
        // The engine reports every leaf and payment category; any other id reads zeros, as from the run.
        return _histories.TryGetValue(categoryId, out var history) ? history : NeedHistory.From(_result, categoryId, _firstDataMonth);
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
    /// one pass over the run's runs of months (a stretch of months with no data is one, <see cref="E.BudgetResult.Runs"/>), the
    /// first time any is asked for, so a far month or a far-dated row costs nothing more.
    /// </summary>
    public Money LowestAvailableFromMonth(Guid categoryId)
    {
        if (_lowestAvailable is null)
        {
            var lowest = Rows.ToDictionary(r => r.Key, r => r.Value.Available);
            foreach (var (m, _) in _result.Runs(Month.Next, _result.Months[^1].Month))
                foreach (var row in m.Categories)
                    lowest[row.CategoryId] = lowest.TryGetValue(row.CategoryId, out var known) && known <= row.Available ? known : row.Available;
            _lowestAvailable = lowest;
        }
        return _lowestAvailable.TryGetValue(categoryId, out var value) ? value : Money.Zero;
    }

    private Dictionary<Guid, long>? _laterAllocated;

    /// <summary>
    /// What is allocated to the category in every month after the viewed one, added up (owner, 4 December 2026; SPEC 4.9,
    /// "Hiding a category"): what hiding it also returns to Unallocated, since a hide sets each of those allocations to zero.
    /// Read from the stored allocations, so a month after the run's end counts too.
    /// </summary>
    public Money LaterAllocated(Guid categoryId)
    {
        _laterAllocated ??= Snapshot.Allocations.Where(a => a.Month > Month.Key)
            .GroupBy(a => a.CategoryId).ToDictionary(g => g.Key, g => g.Sum(a => a.AmountCents));
        return Money.FromCents(_laterAllocated.GetValueOrDefault(categoryId));
    }

    private HashSet<Guid>? _allocatedLater;

    /// <summary>
    /// Whether the category has any allocation in a month after the viewed one (owner, 4 December 2026): judged per row, never
    /// by <see cref="LaterAllocated"/>'s sum, since allocations that add up to zero still move money between months and a hide
    /// still clears them. No writer stores a zero (a zero removes its row; imports before December 2026 stored some, which this skips), so any later row counts.
    /// </summary>
    public bool HasLaterAllocations(Guid categoryId)
    {
        _allocatedLater ??= Snapshot.Allocations.Where(a => a.Month > Month.Key && a.AmountCents != 0).Select(a => a.CategoryId).ToHashSet();
        return _allocatedLater.Contains(categoryId);
    }

    /// <summary>
    /// The lowest Unallocated of every month from the viewed month to today's month, both included, whichever comes first
    /// (owner, 3 December 2026; SPEC 4.6). The run covers both, and every month between, so none is missed.
    /// </summary>
    public Money LowestUnallocatedToToday() =>
        Month <= Snapshot.CurrentMonth ? LowestUnallocated(Month, Snapshot.CurrentMonth) : LowestUnallocated(Snapshot.CurrentMonth, Month);

    /// <summary>
    /// The lowest Unallocated of every month from <paramref name="from"/> to <paramref name="to"/>, both included, and the
    /// viewed month's. Every month asked for must be inside the run (<see cref="RunRange"/>). Read run by run
    /// (<see cref="E.BudgetResult.Runs"/>): the months of a stretch with no data share one Unallocated.
    /// </summary>
    public Money LowestUnallocated(YearMonth from, YearMonth to)
    {
        var lowest = MonthResult.Unallocated;
        foreach (var (m, _) in _result.Runs(from, to))
            if (m.Unallocated < lowest) lowest = m.Unallocated;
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

    /// <summary>
    /// The engine inputs built once and every entry classified once (<see cref="E.BudgetCalculator.Prepare"/>), for the
    /// budget's first and last data months and every run of the request: months with an allocation or an entry that has a
    /// budget effect (owner, 3 December 2026). Loan interest, a tracking row or any other row with no effect never makes a
    /// month a data month, so the run range, each need's history and the funding averages agree with the calculator.
    /// </summary>
    private static E.BudgetCalculator.PreparedBudget Prepare(BudgetSnapshot snapshot)
    {
        try
        {
            return E.BudgetCalculator.Prepare(snapshot.ToEngineInputs());
        }
        catch (Exception e) when (IsStoredDataRefusal(e))
        {
            throw CouldNotWorkOut(e);
        }
    }

    /// <summary>
    /// The refusal when the engine refuses a stored row: the budget read's, and the reports' that read every entry (docs/SPEC.md
    /// 4.28), so a row that breaks one breaks the other with the same words.
    /// </summary>
    public static ApiProblem CouldNotWorkOut(Exception e) =>
        ApiProblem.Conflict($"The budget could not be worked out from the stored data: {(e is ArgumentException ? e.Message : StoredAmountWords)}");

    /// <summary>
    /// Why stored data made an engine run throw: the engine's refusal of a row (<see cref="ArgumentException"/>, its own words), or
    /// stored amounts its checked arithmetic cannot add (<see cref="OverflowException"/>, which the card step also throws when its
    /// figures cannot be shared), which no write path makes since amounts are bounded (<see cref="AmountBounds"/>); the overflow
    /// answers fixed words, its message never reaching a person. Nothing else is caught: a bug takes the ordinary 500 path and its
    /// Error event.
    /// </summary>
    public static bool IsStoredDataRefusal(Exception e) => e is ArgumentException or OverflowException;

    /// <summary>The fixed words for stored amounts the engine cannot add.</summary>
    public const string StoredAmountWords = "an amount is beyond the largest amount the app can hold.";

    /// <summary>Each category's first non-zero Available from today's month to the last month with data (see <see cref="MoneyAhead"/>).</summary>
    public static MoneyAhead CalculateMoneyAhead(BudgetSnapshot snapshot)
    {
        var current = snapshot.CurrentMonth;
        var prepared = Prepare(snapshot);
        var last = prepared.DataMonths.Last is { } lastData && lastData > current ? lastData : current;
        var result = Calculate(prepared, current, last);
        var firstHeld = new Dictionary<Guid, (YearMonth, long)>();
        // Run by run: a stretch of months with no data has one set of figures, first held in its first month.
        foreach (var (m, _) in result.Runs(current, last))
            foreach (var row in m.Categories)
                if (row.Available.Cents != 0) firstHeld.TryAdd(row.CategoryId, (m.Month, row.Available.Cents));
        return new MoneyAhead(firstHeld, current);
    }

    /// <summary>Runs the engine over the months from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static E.BudgetResult Calculate(E.BudgetCalculator.PreparedBudget prepared, YearMonth from, YearMonth to)
    {
        try
        {
            return prepared.Calculate(from, to);
        }
        catch (Exception e) when (IsStoredDataRefusal(e))
        {
            throw CouldNotWorkOut(e);
        }
    }

    /// <summary>The month's engine row for a category, or zeros for one the engine does not report.</summary>
    public E.CategoryMonth Row(Guid categoryId) => Rows.GetValueOrDefault(categoryId) ?? E.CategoryMonth.Empty(categoryId);

    /// <summary>Today's month's engine row for a category, or zeros for one the engine does not report.</summary>
    public E.CategoryMonth CurrentRow(Guid categoryId) => CurrentRows.GetValueOrDefault(categoryId) ?? E.CategoryMonth.Empty(categoryId);
}

/// <summary>The period Fund until next pay funds: the pay's name and date, and the last day funded (the day before it).</summary>
public sealed record UntilPayPeriod(string PayName, DateOnly PayDate, DateOnly Through);
