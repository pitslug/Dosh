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
    {
        ArgumentNullException.ThrowIfNull(carries);
        ArgumentNullException.ThrowIfNull(allocations);
        if (from == default) throw new ArgumentException("No first month given.", nameof(from));
        if (firstDataMonth is { } first && first == default) throw new ArgumentException("The first data month is not a valid month.", nameof(firstDataMonth));
        if (carries.Count != allocations.Count) throw new ArgumentException("One carry and one allocation are needed for each month.", nameof(allocations));
        _firstDataMonth = firstDataMonth;
        _from = from;
        _carries = carries.ToArray();
        _allocations = allocations.ToArray();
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
            rows.Select(r => r?.Allocated ?? Money.Zero).ToList());
    }

    /// <summary>The carry-over into the month, floored at zero.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The month is outside the run and not before the first data month.</exception>
    public Money CarryInto(YearMonth month) => IndexOf(month) is { } i ? _carries[i].ClampToZero() : Money.Zero;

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
