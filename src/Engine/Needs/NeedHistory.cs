using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Needs;

/// <summary>
/// One category's carry-over into each month and allocation in each month, taken from the engine run for the
/// request (SPEC 2.2). A month before the budget's first data month reads zero; any other month the run did not
/// cover throws, so a need never silently reads zero for a month it should have seen.
/// </summary>
public sealed class NeedHistory
{
    private readonly YearMonth? _firstDataMonth;
    private readonly YearMonth _from;
    private readonly int _count;
    // A history read from arrays, or one with an allocation added to another (_added), worked out only as far as it is read.
    private readonly Money[] _carries = [];
    private readonly Money[] _allocations = [];
    private readonly Money[]? _availables;
    private readonly Added? _added;
    private readonly Func<DateOnly, Money>? _activityBefore;
    // When set, the arrays hold one figure per block of months (an engine run's stretch of months with no data shares one),
    // and this is the place of each block's first month; otherwise one figure per month.
    private readonly int[]? _blockStarts;

    /// <summary>Creates the history for consecutive months starting at <paramref name="from"/>.</summary>
    /// <param name="firstDataMonth">The budget's first month with a transaction or allocation, or null for an empty budget.</param>
    /// <param name="from">The first month the run covered.</param>
    /// <param name="carries">The carry into each month, one per month from <paramref name="from"/>.</param>
    /// <param name="allocations">The allocation in each month, one per month from <paramref name="from"/>.</param>
    /// <exception cref="ArgumentException">The lists differ in length, or a month is not valid.</exception>
    public NeedHistory(YearMonth? firstDataMonth, YearMonth from, IReadOnlyList<Money> carries, IReadOnlyList<Money> allocations)
        : this(firstDataMonth, from, carries, allocations, null)
    {
    }

    /// <summary>Creates the history with the category's Available in each month, which <see cref="WithAllocationAdded"/> needs.</summary>
    /// <param name="availables">The Available in each month, one per month from <paramref name="from"/>, or null when unknown.</param>
    /// <param name="activityBefore">The category's activity in a day's month before the day (<see cref="DatedActivityOf"/>), or null for none.</param>
    public NeedHistory(YearMonth? firstDataMonth, YearMonth from, IReadOnlyList<Money> carries, IReadOnlyList<Money> allocations, IReadOnlyList<Money>? availables, Func<DateOnly, Money>? activityBefore = null)
    {
        ArgumentNullException.ThrowIfNull(carries);
        ArgumentNullException.ThrowIfNull(allocations);
        if (from == default) throw new ArgumentException("No first month given.", nameof(from));
        if (firstDataMonth is { } first && first == default) throw new ArgumentException("The first data month is not a valid month.", nameof(firstDataMonth));
        if (carries.Count != allocations.Count) throw new ArgumentException("One carry and one allocation are needed for each month.", nameof(allocations));
        if (availables is not null && availables.Count != carries.Count) throw new ArgumentException("One Available is needed for each month.", nameof(availables));
        _firstDataMonth = firstDataMonth;
        _from = from;
        _carries = carries.ToArray();
        _allocations = allocations.ToArray();
        _availables = availables?.ToArray();
        _activityBefore = activityBefore;
        _count = _carries.Length;
    }

    /// <summary>
    /// A history over arrays made for it alone and never changed afterwards, so they are not copied again: one figure per block
    /// of the <paramref name="count"/> months, each block starting at its place in <paramref name="blockStarts"/>, or one per
    /// month when that is null.
    /// </summary>
    private NeedHistory(YearMonth? firstDataMonth, YearMonth from, Money[] carries, Money[] allocations, Money[] availables, int[]? blockStarts, int count,
        Func<DateOnly, Money>? activityBefore)
    {
        _activityBefore = activityBefore;
        _firstDataMonth = firstDataMonth;
        _from = from;
        _carries = carries;
        _allocations = allocations;
        _availables = availables;
        _blockStarts = blockStarts;
        _count = count;
    }

    /// <summary>A history reading as <paramref name="added"/>'s base with its allocation added.</summary>
    private NeedHistory(YearMonth? firstDataMonth, YearMonth from, Added added)
    {
        _firstDataMonth = firstDataMonth;
        _from = from;
        _added = added;
        _count = added.Base._count;
    }

    private bool HasAvailables => _added is not null || _availables is not null;

    /// <summary>
    /// The history as it would read with <paramref name="add"/> more allocated to the category in <paramref name="month"/>:
    /// that month's allocation and Available rise by it, and the carry into each later month of the run follows (2.4 step 1:
    /// the carry is the Available before it, floored at zero). Exact, because a category's own Available is carry +
    /// allocated + activity, and its activity does not depend on what is allocated.
    /// </summary>
    /// <remarks>
    /// Nothing is copied: the new history reads through this one, and works out the carries after the month only as far as
    /// it is read (funding a period reads the month after), so a run reaching a far-future data month costs nothing here.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The history was made without Available figures.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The month is not in the run.</exception>
    public NeedHistory WithAllocationAdded(YearMonth month, Money add)
    {
        if (!HasAvailables) throw new InvalidOperationException("This history was made without Available figures.");
        if (month == default) throw new ArgumentException("The month is not a valid month.", nameof(month));
        var k = month - _from;
        if (k < 0 || k >= _count)
            throw new ArgumentOutOfRangeException(nameof(month), month, $"The history covers {_from} to {_from.AddMonths(_count - 1)} only.");
        // The month now holds an allocation, so it is a data month even if it read zero before.
        var first = _firstDataMonth is { } known && known <= month ? known : month;
        return new NeedHistory(first, _from, new Added(this, k, add));
    }

    /// <summary>
    /// An allocation added to month <see cref="K"/> of a base history: that month's allocation and Available rise by it, and
    /// each later carry follows the Available before it (floored at zero), month by month, until a carry no longer changes;
    /// every month after that reads as the base. The later months are worked out once, in order, as far as they are read.
    /// </summary>
    private sealed class Added(NeedHistory @base, int k, Money add)
    {
        public NeedHistory Base { get; } = @base;
        public int K { get; } = k;
        public Money Add { get; } = add;

        private readonly List<(Money Carry, Money Available)> _after = new(); // months K + 1 on
        private bool _settled;

        public Money CarryAt(int i) => i > K && Reach(i) ? _after[i - K - 1].Carry : Base.CarryAt(i);

        public Money AllocationAt(int i) => i == K ? Base.AllocationAt(i) + Add : Base.AllocationAt(i);

        public Money AvailableAt(int i) =>
            i == K ? Base.AvailableAt(i) + Add : i > K && Reach(i) ? _after[i - K - 1].Available : Base.AvailableAt(i);

        /// <summary>Works out the months up to <paramref name="i"/>; true when month i changed, false when it reads as the base.</summary>
        private bool Reach(int i)
        {
            while (!_settled && K + 1 + _after.Count <= i)
            {
                var j = K + 1 + _after.Count;
                var availableBefore = _after.Count == 0 ? AvailableAt(K) : _after[^1].Available;
                var carry = availableBefore.ClampToZero();
                var change = carry - Base.CarryAt(j).ClampToZero();
                if (change.IsZero) _settled = true;
                else _after.Add((carry, Base.AvailableAt(j) + change));
            }
            return i - K - 1 < _after.Count;
        }
    }

    /// <summary>How many month figures (a carry, an allocation or an Available) have been read from this history: the counted cost tests read it.</summary>
    internal int Reads { get; private set; }

    private Money CarryAt(int i)
    {
        Reads++;
        return _added is { } a ? a.CarryAt(i) : _carries[Slot(i)];
    }

    private Money AllocationAt(int i)
    {
        Reads++;
        return _added is { } a ? a.AllocationAt(i) : _allocations[Slot(i)];
    }

    private Money AvailableAt(int i)
    {
        Reads++;
        return _added is { } a ? a.AvailableAt(i) : _availables![Slot(i)];
    }

    /// <summary>
    /// The last month, from <paramref name="month"/> on, whose carry, allocation and Available are held as one figure with
    /// <paramref name="month"/>'s: the end of the engine's stretch of months with no data that holds it, where every month
    /// carries in what it holds and allocates nothing. The month itself for a data month, a history read month by month, or
    /// one with an allocation added.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    internal YearMonth StretchEnd(YearMonth month)
    {
        if (_added is not null || _blockStarts is null || IndexOf(month) is not { } i) return month;
        var block = MonthList.BlockOf(_blockStarts, i);
        var end = (block + 1 < _blockStarts.Length ? _blockStarts[block + 1] : _count) - 1;
        return _from.AddMonths(end);
    }

    /// <summary>Where month <paramref name="i"/>'s figures are held.</summary>
    private int Slot(int i) => _blockStarts is null ? i : MonthList.BlockOf(_blockStarts, i);

    /// <summary>
    /// The history of every category the run reports, in one pass over the run (a budget read builds them all, so it never
    /// searches every month once per category). Each reads exactly as <see cref="From"/> gives it; a category the run never
    /// reports is absent (<see cref="From"/> gives it zeros).
    /// </summary>
    public static IReadOnlyDictionary<Guid, NeedHistory> AllFrom(BudgetResult result, YearMonth? firstDataMonth)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Months.Count == 0) throw new ArgumentException("The run covered no month.", nameof(result));
        if (firstDataMonth is { } first && first == default) throw new ArgumentException("The first data month is not a valid month.", nameof(firstDataMonth));
        var (blocks, starts) = BlocksOf(result);
        var columns = new Dictionary<Guid, (Money[] Carries, Money[] Allocations, Money[] Availables)>();
        for (var i = 0; i < blocks.Count; i++)
            foreach (var row in blocks[i].Categories)
            {
                if (!columns.TryGetValue(row.CategoryId, out var column))
                    columns[row.CategoryId] = column = (new Money[blocks.Count], new Money[blocks.Count], new Money[blocks.Count]);
                column.Carries[i] = row.Carry;
                column.Allocations[i] = row.Allocated;
                column.Availables[i] = row.Available;
            }
        var from = result.Months[0].Month;
        var count = result.Months.Count;
        return columns.ToDictionary(c => c.Key, c => new NeedHistory(firstDataMonth, from, c.Value.Carries, c.Value.Allocations, c.Value.Availables, starts, count, DatedActivityOf(result, c.Key)));
    }

    /// <summary>The history of a category from an engine run. A month in which the run has no row for it reads zero.</summary>
    public static NeedHistory From(BudgetResult result, Guid categoryId, YearMonth? firstDataMonth)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Months.Count == 0) throw new ArgumentException("The run covered no month.", nameof(result));
        if (firstDataMonth is { } first && first == default) throw new ArgumentException("The first data month is not a valid month.", nameof(firstDataMonth));
        var (blocks, starts) = BlocksOf(result);
        var rows = blocks.Select(m => m.Categories.FirstOrDefault(c => c.CategoryId == categoryId)).ToList();
        return new NeedHistory(
            firstDataMonth,
            result.Months[0].Month,
            rows.Select(r => r?.Carry ?? Money.Zero).ToArray(),
            rows.Select(r => r?.Allocated ?? Money.Zero).ToArray(),
            rows.Select(r => r?.Available ?? Money.Zero).ToArray(),
            starts,
            result.Months.Count,
            DatedActivityOf(result, categoryId));
    }

    /// <summary>
    /// The run's months as blocks of months with the same figures and the place of each block's first month: the calculator's
    /// own blocks (a stretch of months with no data is one), so a history costs what the data months cost however long the run;
    /// one figure per month for a run made some other way.
    /// </summary>
    private static (IReadOnlyList<BudgetMonth> Blocks, int[]? Starts) BlocksOf(BudgetResult result) =>
        result.Months is MonthList list ? (list.Blocks.Select(b => b.First).ToList(), list.Starts) : (result.Months, null);

    /// <summary>The carry-over into the month, floored at zero.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    public Money CarryInto(YearMonth month) => IndexOf(month) is { } i ? CarryAt(i).ClampToZero() : Money.Zero;

    /// <summary>The category's Available at the end of the month (spare's later-month check reads it).</summary>
    /// <exception cref="InvalidOperationException">The history was made without Available figures.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    internal Money AvailableIn(YearMonth month)
    {
        if (!HasAvailables) throw new InvalidOperationException("This history was made without Available figures.");
        return IndexOf(month) is { } i ? AvailableAt(i) : Money.Zero;
    }

    /// <summary>The allocation in the month.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    public Money AllocatedIn(YearMonth month) => IndexOf(month) is { } i ? AllocationAt(i) : Money.Zero;

    /// <summary>
    /// The category's activity (cash, credit and payment, 2.4) from entries dated in <paramref name="day"/>'s month before that
    /// day: the one dated figure a history holds, read only for a need by a date's half-way date (SPEC 2.2). It comes from the
    /// preparation the run was made from; a month with no data holds none, a history made by hand has none (zero), and one
    /// with an allocation added reads its base's (an allocation changes no activity).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    public Money ActivityBefore(DateOnly day)
    {
        if (IndexOf(YearMonth.From(day)) is null) return Money.Zero;
        Reads++;
        return _added is { } a ? a.Base.ActivityBefore(day) : _activityBefore?.Invoke(day) ?? Money.Zero;
    }

    /// <summary>
    /// A category's dated activity from an engine run (<see cref="ActivityBefore"/>), for a history made from the run's own
    /// figures; null when the run was not made by the calculator.
    /// </summary>
    public static Func<DateOnly, Money>? DatedActivityOf(BudgetResult result, Guid categoryId)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Prepared is { } prepared ? day => prepared.ActivityBefore(categoryId, day) : null;
    }

    /// <summary>The allocations from <paramref name="first"/> to <paramref name="last"/>, both included; zero when last is before first.</summary>
    public Money AllocatedFrom(YearMonth first, YearMonth last)
    {
        if (last < first) return Money.Zero;
        // Months before the first data month hold nothing, so the sum starts there however far back it was asked.
        if (_firstDataMonth is { } dataStart && first < dataStart)
        {
            if (last < dataStart) return Money.Zero;
            first = dataStart;
        }
        else if (_firstDataMonth is null && first < _from)
        {
            if (last < _from) return Money.Zero;
            first = _from;
        }
        int from = IndexOf(first) ?? 0, to = IndexOf(last) ?? -1;
        var total = Money.Zero;
        for (var i = from; i <= to; i++) total += AllocationAt(i);
        return total;
    }

    /// <summary>The month's place in the run, null for a month that reads zero, or a throw for one the run missed.</summary>
    private int? IndexOf(YearMonth month)
    {
        if (month == default) throw new ArgumentException("The month is not a valid month.", nameof(month));
        var before = _firstDataMonth is { } dataStart ? month < dataStart : month < _from;
        if (before) return null;
        var i = month - _from;
        if (i < 0 || i >= _count)
            throw new ArgumentOutOfRangeException(nameof(month), month, $"The history covers {_from} to {_from.AddMonths(_count - 1)} only.");
        return i;
    }
}
