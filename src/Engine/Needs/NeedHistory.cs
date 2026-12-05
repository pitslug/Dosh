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
    private readonly Money[] _carries;
    private readonly Money[] _allocations;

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
    public NeedHistory(YearMonth? firstDataMonth, YearMonth from, IReadOnlyList<Money> carries, IReadOnlyList<Money> allocations, IReadOnlyList<Money>? availables)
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
    }

    /// <summary>A history over arrays made for it alone and never changed afterwards, so they are not copied again.</summary>
    private NeedHistory(YearMonth? firstDataMonth, YearMonth from, Money[] carries, Money[] allocations, Money[] availables)
    {
        _firstDataMonth = firstDataMonth;
        _from = from;
        _carries = carries;
        _allocations = allocations;
        _availables = availables;
    }

    private readonly Money[]? _availables;

    /// <summary>
    /// The history as it would read with <paramref name="add"/> more allocated to the category in <paramref name="month"/>:
    /// that month's allocation and Available rise by it, and the carry into each later month of the run follows (2.4 step 1:
    /// the carry is the Available before it, floored at zero). Exact, because a category's own Available is carry +
    /// allocated + activity, and its activity does not depend on what is allocated.
    /// </summary>
    /// <exception cref="InvalidOperationException">The history was made without Available figures.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The month is not in the run.</exception>
    public NeedHistory WithAllocationAdded(YearMonth month, Money add)
    {
        if (_availables is null) throw new InvalidOperationException("This history was made without Available figures.");
        if (month == default) throw new ArgumentException("The month is not a valid month.", nameof(month));
        var k = month - _from;
        if (k < 0 || k >= _carries.Length)
            throw new ArgumentOutOfRangeException(nameof(month), month, $"The history covers {_from} to {_from.AddMonths(_carries.Length - 1)} only.");
        var carries = (Money[])_carries.Clone();
        var allocations = (Money[])_allocations.Clone();
        var availables = (Money[])_availables.Clone();
        allocations[k] += add;
        availables[k] += add;
        for (var j = k + 1; j < carries.Length; j++)
        {
            var carry = availables[j - 1].ClampToZero();
            var change = carry - carries[j].ClampToZero();
            if (change.IsZero) break;
            carries[j] = carry;
            availables[j] += change;
        }
        // The month now holds an allocation, so it is a data month even if it read zero before.
        var first = _firstDataMonth is { } known && known <= month ? known : month;
        return new NeedHistory(first, _from, carries, allocations, availables);
    }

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
        var count = result.Months.Count;
        var columns = new Dictionary<Guid, (Money[] Carries, Money[] Allocations, Money[] Availables)>();
        for (var i = 0; i < count; i++)
            foreach (var row in result.Months[i].Categories)
            {
                if (!columns.TryGetValue(row.CategoryId, out var column))
                    columns[row.CategoryId] = column = (new Money[count], new Money[count], new Money[count]);
                column.Carries[i] = row.Carry;
                column.Allocations[i] = row.Allocated;
                column.Availables[i] = row.Available;
            }
        var from = result.Months[0].Month;
        return columns.ToDictionary(c => c.Key, c => new NeedHistory(firstDataMonth, from, c.Value.Carries, c.Value.Allocations, c.Value.Availables));
    }

    /// <summary>The history of a category from an engine run. A month in which the run has no row for it reads zero.</summary>
    public static NeedHistory From(BudgetResult result, Guid categoryId, YearMonth? firstDataMonth)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Months.Count == 0) throw new ArgumentException("The run covered no month.", nameof(result));
        var rows = result.Months.Select(m => m.Categories.FirstOrDefault(c => c.CategoryId == categoryId)).ToList();
        return new NeedHistory(
            firstDataMonth,
            result.Months[0].Month,
            rows.Select(r => r?.Carry ?? Money.Zero).ToList(),
            rows.Select(r => r?.Allocated ?? Money.Zero).ToList(),
            rows.Select(r => r?.Available ?? Money.Zero).ToList());
    }

    /// <summary>The carry-over into the month, floored at zero.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    public Money CarryInto(YearMonth month) => IndexOf(month) is { } i ? _carries[i].ClampToZero() : Money.Zero;

    /// <summary>The category's Available at the end of the month (spare's later-month check reads it).</summary>
    /// <exception cref="InvalidOperationException">The history was made without Available figures.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    internal Money AvailableIn(YearMonth month)
    {
        if (_availables is null) throw new InvalidOperationException("This history was made without Available figures.");
        return IndexOf(month) is { } i ? _availables[i] : Money.Zero;
    }

    /// <summary>The allocation in the month.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    public Money AllocatedIn(YearMonth month) => IndexOf(month) is { } i ? _allocations[i] : Money.Zero;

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
        for (var i = from; i <= to; i++) total += _allocations[i];
        return total;
    }

    /// <summary>The month's place in the run, null for a month that reads zero, or a throw for one the run missed.</summary>
    private int? IndexOf(YearMonth month)
    {
        if (month == default) throw new ArgumentException("The month is not a valid month.", nameof(month));
        var before = _firstDataMonth is { } dataStart ? month < dataStart : month < _from;
        if (before) return null;
        var i = month - _from;
        if (i < 0 || i >= _carries.Length)
            throw new ArgumentOutOfRangeException(nameof(month), month, $"The history covers {_from} to {_from.AddMonths(_carries.Length - 1)} only.");
        return i;
    }
}
