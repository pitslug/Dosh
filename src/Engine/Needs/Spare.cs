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
    /// (<see cref="Need.AllocationTarget"/>), never below zero. The monthly buffer has no exception: in a long month its
    /// target is BufferFor(m), below zero, so its spare is its release amount; in a short month, what it holds above its
    /// Needed. So a source with anything spare is not underfunded, and taking its spare leaves it not underfunded, sends no
    /// month from this one on below zero and lowers no month's Unallocated.
    /// </summary>
    /// <param name="need">The category's need, or null.</param>
    /// <param name="month">The viewed month.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <param name="history">The category's history; required with a need.</param>
    /// <param name="allocatedInMonth">The category's allocation in the month.</param>
    /// <param name="lowestAvailableFromMonth">The lowest Available the category has from the month through the last month with data.</param>
    public static Money For(Need? need, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory? history, Money allocatedInMonth, Money lowestAvailableFromMonth)
    {
        var forward = lowestAvailableFromMonth.ClampToZero();
        if (need is null) return forward;
        ArgumentNullException.ThrowIfNull(history);
        var aboveTarget = (allocatedInMonth - need.AllocationTarget(month, nominatedWeekday, history)).ClampToZero();
        return Money.Min(forward, aboveTarget);
    }
}
