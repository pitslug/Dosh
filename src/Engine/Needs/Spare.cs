namespace Budgeting.Engine.Needs;

/// <summary>
/// A category's spare money (owner, 3 December 2026; SPEC 2.2, "Spare"): what fund underfunded may take from it for other
/// categories. One pure rule that the read's <c>spareCents</c> and the write both call.
/// </summary>
public static class Spare
{
    /// <summary>
    /// With no need: the lowest Available the category has from the month through the last month with data, never below
    /// zero. With a need: the smaller of that and what the month's allocation is above the need's allocation target
    /// (<see cref="Need.AllocationTarget"/>), never below zero, and then no more than can be taken without raising the need's
    /// Underfunded in any later month through the last month with data (owner, 3 December 2026): taking money from the month
    /// lowers what every later month carries in. The monthly buffer has no exception: in a long month its target is
    /// BufferFor(m), below zero, so its spare is its release amount; in a short month, what it holds above its Needed. So a
    /// source with anything spare is not underfunded, and taking its spare leaves it not underfunded in the month or any
    /// later one, sends no month from this one on below zero and lowers no month's Unallocated.
    /// </summary>
    /// <param name="need">The category's need, or null.</param>
    /// <param name="month">The viewed month.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <param name="history">
    /// The category's history; required with a need, with Available figures (<see cref="NeedHistory.WithAllocationAdded"/>)
    /// and covering every month through <paramref name="lastDataMonth"/>.
    /// </param>
    /// <param name="allocatedInMonth">The category's allocation in the month.</param>
    /// <param name="lowestAvailableFromMonth">The lowest Available the category has from the month through the last month with data.</param>
    /// <param name="lastDataMonth">
    /// The last later month checked: the API passes the later of the budget's last month with a transaction or allocation and
    /// today's month (owner, 3 December 2026).
    /// </param>
    public static Money For(Need? need, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory? history, Money allocatedInMonth, Money lowestAvailableFromMonth, YearMonth lastDataMonth)
    {
        var forward = lowestAvailableFromMonth.ClampToZero();
        if (need is null) return forward;
        ArgumentNullException.ThrowIfNull(history);
        var aboveTarget = (allocatedInMonth - need.AllocationTarget(month, nominatedWeekday, history)).ClampToZero();
        var spare = Money.Min(forward, aboveTarget);
        return LargestTakeLeavingLaterMonths(need, month, nominatedWeekday, history, lastDataMonth, spare);
    }

    /// <summary>
    /// The largest take up to <paramref name="upTo"/> after which no month from the one after <paramref name="month"/>
    /// through <paramref name="lastDataMonth"/> is more underfunded than before. A later month's Underfunded never falls as
    /// the take grows (every carry, and so every target, can only move against it), so the takes that pass form a run from
    /// zero and a binary search over cents finds its end exactly.
    /// </summary>
    private static Money LargestTakeLeavingLaterMonths(Need need, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, YearMonth lastDataMonth, Money upTo)
    {
        if (!upTo.IsPositive || lastDataMonth <= month) return upTo;
        var before = new List<Money>();
        for (var m = month.Next; m <= lastDataMonth; m = m.Next)
            before.Add(need.Underfunded(m, nominatedWeekday, history, history.AllocatedIn(m)));

        bool Leaves(long take)
        {
            var after = history.WithAllocationAdded(month, Money.FromCents(-take));
            var i = 0;
            for (var m = month.Next; m <= lastDataMonth; m = m.Next, i++)
                if (need.Underfunded(m, nominatedWeekday, after, after.AllocatedIn(m)) > before[i]) return false;
            return true;
        }

        // Cost, recorded and not fixed (review of 3 December 2026): every step copies the history and judges each month to
        // lastDataMonth, and the read does this for every source leaf, so one far-future allocation or transaction (years
        // ahead) makes each step scan every month to it, up to about 40 steps a leaf when the cap binds. The first check
        // below passes in the common case, so most leaves pay one scan.
        if (Leaves(upTo.Cents)) return upTo;
        long low = 0, high = upTo.Cents; // Leaves(low) holds; Leaves(high) does not.
        while (high - low > 1)
        {
            var mid = low + (high - low) / 2;
            if (Leaves(mid)) low = mid; else high = mid;
        }
        return Money.FromCents(low);
    }
}
