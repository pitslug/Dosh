using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Needs;

/// <summary>One weekly or fortnightly need's part in a month's buffer figure (SPEC 2.2, "The monthly buffer").</summary>
/// <param name="Plan">The need's Plan figure at the Month scale, as Plan mode shows it (the annual amount / 12, rounded).</param>
/// <param name="Base">The need's month figure before any carry: the amount for each nominated weekday in the month (a
/// fortnightly need's half a fortnight each, a half cent rounded up), the figure Needed starts from.</param>
public readonly record struct BufferPart(Money Plan, Money Base)
{
    /// <summary>Plan less base: positive in a short month (fewer weekdays than average), negative in a long one.</summary>
    public Money Difference => Plan - Base;
}

/// <summary>What Release would take back from the buffer now, and the allocation the client sends to do it.</summary>
/// <param name="Release">How much the button would release, zero or more.</param>
/// <param name="SetTo">The month's allocation after the release: the allocation now less <paramref name="Release"/>.</param>
public readonly record struct BufferRelease(Money Release, Money SetTo);

/// <summary>One month of the buffer's outlook.</summary>
/// <param name="Month">The month.</param>
/// <param name="Change">What the month puts in (positive) or takes out (negative).</param>
/// <param name="HoldsAfter">What the buffer holds after the month.</param>
/// <param name="IsLong">True when the month has more nominated weekdays than average (BufferFor below zero).</param>
public readonly record struct BufferOutlookMonth(YearMonth Month, Money Change, Money HoldsAfter, bool IsLong);

/// <summary>The buffer's outlook: the months in order, and the lowest it reaches (the first such month on a tie).</summary>
public sealed record BufferOutlook(IReadOnlyList<BufferOutlookMonth> Months, Money Lowest, YearMonth LowestMonth);

/// <summary>
/// The rule for which needs a monthly buffer counts and what each adds (SPEC 2.2, "The monthly buffer"): every weekly and
/// fortnightly need, and nothing else. Monthly needs, needs by a date and a buffer's own need are not counted.
/// </summary>
public static class MonthlyBuffer
{
    /// <summary>The need's part in the month, or null for a need the buffer does not count.</summary>
    public static BufferPart? PartFor(Need need, YearMonth month, DayOfWeek nominatedWeekday)
    {
        ArgumentNullException.ThrowIfNull(need);
        if (month == default) throw new ArgumentException("The month is not a valid month.", nameof(month));
        Weekdays.ValidateWeekday(nominatedWeekday, nameof(nominatedWeekday));
        return need switch
        {
            WeeklyNeed weekly => new BufferPart(weekly.PlanFigure(Scale.Month), weekly.PerWeek * Weekdays.CountInMonth(month, nominatedWeekday)),
            FortnightlyNeed fortnightly => new BufferPart(fortnightly.PlanFigure(Scale.Month), fortnightly.MonthFigure(month, nominatedWeekday)),
            _ => null,
        };
    }

    /// <summary>BufferFor(m): the sum of every counted need's difference (Plan less base) in the month, signed.</summary>
    public static Money For(IEnumerable<Need> needs, YearMonth month, DayOfWeek nominatedWeekday)
    {
        ArgumentNullException.ThrowIfNull(needs);
        var total = Money.Zero;
        foreach (var need in needs)
            if (PartFor(need, month, nominatedWeekday) is { } part) total += part.Difference;
        return total;
    }
}

/// <summary>
/// The monthly buffer's need (SPEC 2.2): weekly and fortnightly needs keep the round month figure, and one category the
/// owner nominates evens them out. In a short month it asks for BufferFor(m), the sum of Plan less base over the needs
/// it counts; in a long month it asks nothing and offers to release the difference back to Unallocated (an ordinary
/// allocation, <see cref="Release"/>). Its Needed reads only those needs as set up, the weekday and the month: never an
/// allocation, a transaction, money carried in or the day. Its Plan figure is zero and nothing falls due on it, so it
/// adds nothing to funded ahead or the Runway.
/// </summary>
public sealed record BufferNeed : Need
{
    private readonly Need[] _counted;

    /// <summary>Creates the buffer's need from the needs of the shown categories; any it does not count are ignored.</summary>
    public BufferNeed(IEnumerable<Need> needs)
    {
        ArgumentNullException.ThrowIfNull(needs);
        _counted = needs.Where(n => n is WeeklyNeed or FortnightlyNeed).ToArray();
    }

    /// <summary>The weekly and fortnightly needs it counts, in the order given.</summary>
    public IReadOnlyList<Need> Counted => _counted;

    /// <summary>BufferFor(m): positive in a short month, negative in a long one.</summary>
    public Money BufferFor(YearMonth month, DayOfWeek nominatedWeekday) => MonthlyBuffer.For(_counted, month, nominatedWeekday);

    /// <summary>max(0, BufferFor(m)). Never reduced by money carried in; the history is not read.</summary>
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        BufferFor(month, nominatedWeekday).ClampToZero();

    /// <summary>BufferFor(m), signed: in a long month below zero, so a release (an allocation down to it) meets it.</summary>
    public override Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        BufferFor(month, nominatedWeekday);

    /// <summary>
    /// In a long month never underfunded, whatever is allocated: only the owner's own typing raises the buffer's
    /// allocation there. In a short month, BufferFor less allocated, never below zero.
    /// </summary>
    public override Money Underfunded(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, Money allocatedInMonth)
    {
        var target = BufferFor(month, nominatedWeekday);
        return target.IsNegative ? Money.Zero : Underfunded(target, allocatedInMonth);
    }

    /// <summary>Equal when it counts equal needs in the same order (the record would otherwise compare the array by reference).</summary>
    public bool Equals(BufferNeed? other) => other is not null && _counted.SequenceEqual(other._counted);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var need in _counted) hash.Add(need);
        return hash.ToHashCode();
    }

    /// <summary>Zero: the buffer is the difference between Plan and the month, so it has no Plan of its own.</summary>
    public override Money PlanFigure(Scale scale) => Money.Zero;

    /// <summary>Zero: nothing falls due on the buffer, so funded ahead and the Runway are as they were without it.</summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday) => Money.Zero;

    /// <summary>
    /// What Release would take back now (SPEC 2.2): in a long month, max(0, allocated - BufferFor(m)), capped so the
    /// buffer's Available does not go below zero in the month or any later month; nothing in any other month. Pressing it twice releases nothing the second
    /// time. Money allocated to the buffer by hand in a long month is on offer again (accepted, not solved).
    /// </summary>
    /// <param name="month">The month.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <param name="allocated">The buffer's allocation in the month.</param>
    /// <param name="available">The lowest Available the buffer has from the month through the last month with data (the
    /// month's own when nothing later is known), so a release never takes a later month below zero.</param>
    public BufferRelease Release(YearMonth month, DayOfWeek nominatedWeekday, Money allocated, Money available)
    {
        var target = BufferFor(month, nominatedWeekday);
        if (!target.IsNegative) return new BufferRelease(Money.Zero, allocated);
        var release = Money.Min((allocated - target).ClampToZero(), available.ClampToZero());
        return new BufferRelease(release, allocated - release);
    }

    /// <summary>
    /// The outlook from the month (SPEC 2.2): the first month is what is still to happen in it (in a short month what Fund
    /// buffer would still add, in a long month what Release would still take), and each later month is BufferFor in full,
    /// starting from what the buffer holds now. It assumes every short month is funded and every long month released.
    /// </summary>
    /// <param name="month">The first month, the one viewed.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <param name="allocated">The buffer's allocation in the first month.</param>
    /// <param name="available">The buffer's Available in the first month: what it holds now.</param>
    /// <param name="months">How many months, the first included.</param>
    /// <param name="lowestAvailable">The release cap (<see cref="Release"/>); the first month's Available when null.</param>
    public BufferOutlook Outlook(YearMonth month, DayOfWeek nominatedWeekday, Money allocated, Money available, int months = 12, Money? lowestAvailable = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(months, 1);
        var list = new List<BufferOutlookMonth>(months);
        var first = BufferFor(month, nominatedWeekday);
        var change = first.IsNegative
            ? -Release(month, nominatedWeekday, allocated, lowestAvailable ?? available).Release
            : Underfunded(first.ClampToZero(), allocated);
        var holds = available + change;
        list.Add(new BufferOutlookMonth(month, change, holds, first.IsNegative));
        for (var k = 1; k < months; k++)
        {
            var m = month.AddMonths(k);
            var figure = BufferFor(m, nominatedWeekday);
            holds += figure;
            list.Add(new BufferOutlookMonth(m, figure, holds, figure.IsNegative));
        }
        var lowest = list[0];
        foreach (var row in list)
            if (row.HoldsAfter < lowest.HoldsAfter) lowest = row;
        return new BufferOutlook(list, lowest.HoldsAfter, lowest.Month);
    }
}
