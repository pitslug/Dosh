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
    /// The category's history; required with a need, with Available figures (the later-month check reads each month's)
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
    /// through <paramref name="lastDataMonth"/> is more underfunded than before (SPEC 2.2, "Spare"). Worked out in one pass,
    /// judging each later month once, so a far-future data month costs one step per month.
    /// </summary>
    /// <remarks>
    /// Why one pass gives the same figure as searching every take. A take t from the month lowers its Available by t, and the
    /// carry into each later month j by d(j) = min(t, P(j)), where P(j) is the lowest Available, floored at zero, from the
    /// month to the one before j (2.4 step 1: a carry is the Available before it, floored, so a lowered carry is lowered
    /// again only by what the next Available still holds). Nothing else in a later month moves: its own allocation and
    /// activity stay. So each later month's Underfunded is a function of what the take removes from the money it counts,
    /// and never falls as that grows, which makes the takes month j allows a run from zero up to a limit L(j); the takes
    /// every month allows are the run up to the smallest L(j). L(j) is worked out from the month's own rule:
    /// <list type="bullet">
    /// <item>Top up weekly, fortnightly or monthly: Underfunded is max(0, figure - carry - allocated), which rises exactly
    /// when d(j) passes the slack s = max(0, carry + allocated - figure); so L(j) = s, unless P(j) is no more than s, when
    /// no take can raise it.</item>
    /// <item>A need by a date: with no cycle the target is minus the carry, the case above with a figure of zero. With a
    /// cycle, Counted falls by the take itself when the cycle began on or before the month (the take is an allocation inside
    /// it), by d(S) when it began later in top up (the carry into its first month S), and not at all when it began later in
    /// set aside. The target T - Counted (over-covered) or ceiling((T - Counted) / months left) only rises as Counted falls,
    /// so Underfunded stays put while Counted stays at or above C*, the least Counted giving a target of at most
    /// Underfunded + allocated: T - K when that K is below zero, otherwise T - K x months left. The month allows a fall of
    /// Counted - C*.</item>
    /// <item>Set aside weekly, fortnightly or monthly, and the monthly buffer: Underfunded reads no carry and the later
    /// allocations are untouched, so no later month limits the take.</item>
    /// </list>
    /// A need kind with no rule here (none today) is judged by <see cref="SearchedTake"/>, the same figure the slow way, so
    /// a new kind never breaks a budget read; <c>SpareKindsSourceTests</c> fails until it is given a rule or listed as
    /// reading no carry. <c>SpareOnePassTests</c> checks the figure against the search over cents on invented budgets.
    /// </remarks>
    internal static Money LargestTakeLeavingLaterMonths(Need need, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, YearMonth lastDataMonth, Money upTo)
    {
        if (!upTo.IsPositive || lastDataMonth <= month) return upTo;
        // A need whose later months read nothing the take changes allows any take.
        if (need is BufferNeed or WeeklyNeed { Mode: NeedMode.SetAside } or FortnightlyNeed { Mode: NeedMode.SetAside } or MonthlyNeed { Mode: NeedMode.SetAside })
            return upTo;
        if (need is not (WeeklyNeed or FortnightlyNeed or MonthlyNeed or BillNeed))
            return SearchedTake(need, month, nominatedWeekday, history, lastDataMonth, upTo);

        var largest = upTo;
        var reach = new List<(YearMonth From, Money P)>(); // P(j) from each month on, until the next entry
        Money ReachInto(YearMonth start)
        {
            for (var i = reach.Count - 1; ; i--)
                if (reach[i].From <= start) return reach[i].P;
        }
        var lowest = history.AvailableIn(month).ClampToZero();
        for (var j = month.Next; j <= lastDataMonth; j = j.Next)
        {
            if (j > month.Next) lowest = Money.Min(lowest, history.AvailableIn(j.Previous).ClampToZero());
            if (reach.Count == 0 || reach[^1].P != lowest) reach.Add((j, lowest));
            if (LimitIn(need, j, month, nominatedWeekday, history, lowest, ReachInto) is { } limit && limit < largest)
            {
                largest = limit;
                if (!largest.IsPositive) break; // nothing can be taken; no later month can allow less
            }

            // The rest of j's stretch of months with no data (the engine's, owner's review 12 December 2026). StretchEnd(j) is
            // past j only when j is itself a month with no data, so its Available equals its floored carry, which P(j) already
            // counts; every later month of the stretch carries in the same and allocates nothing, so P stays put and only the
            // need's own month rule can tell the months apart. A monthly need's figure is the same in each; a weekly or
            // fortnightly need's grows with the nominated weekdays in the month (it never falls as they rise), so the month
            // with the most allows the least (a smaller slack). A new weekly-style kind keeps that, or is judged month by
            // month. A need by a date's cycle moves every month, so each month of a stretch is judged.
            if (need is BillNeed) continue;
            var end = history.StretchEnd(j);
            if (end > lastDataMonth) end = lastDataMonth;
            if (end <= j) continue;
            if (need is not MonthlyNeed
                && LimitIn(need, MostWeekdays(j.Next, end, nominatedWeekday), month, nominatedWeekday, history, lowest, ReachInto) is { } most
                && most < largest)
            {
                largest = most;
                if (!largest.IsPositive) break;
            }
            j = end;
        }
        return largest;
    }

    /// <summary>The first month from <paramref name="from"/> to <paramref name="to"/> with the most of the weekday (five at most).</summary>
    private static YearMonth MostWeekdays(YearMonth from, YearMonth to, DayOfWeek weekday)
    {
        var best = from;
        var most = Scheduling.Weekdays.CountInMonth(from, weekday);
        for (var m = from; most < 5 && m < to;)
        {
            m = m.Next;
            var count = Scheduling.Weekdays.CountInMonth(m, weekday);
            if (count > most) (best, most) = (m, count);
        }
        return best;
    }

    /// <summary>
    /// The largest take month <paramref name="j"/> allows (L(j) above), or null when no take raises its Underfunded.
    /// <paramref name="reachInto"/> gives P for any month from the one after the viewed month through j.
    /// </summary>
    private static Money? LimitIn(Need need, YearMonth j, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, Money reach, Func<YearMonth, Money> reachInto)
    {
        Money? CarryLimit(Money figure)
        {
            var slack = (history.CarryInto(j) + history.AllocatedIn(j) - figure).ClampToZero();
            return reach <= slack ? null : slack;
        }

        switch (need)
        {
            case WeeklyNeed { Mode: NeedMode.TopUp } weekly:
                return CarryLimit(weekly.MonthFigure(j, nominatedWeekday));
            case FortnightlyNeed { Mode: NeedMode.TopUp } fortnightly:
                return CarryLimit(fortnightly.MonthFigure(j, nominatedWeekday));
            case MonthlyNeed { Mode: NeedMode.TopUp } monthly:
                return CarryLimit(monthly.Amount);
            case BillNeed bill:
            {
                if (bill.CycleFor(j, history) is not { } cycle) return CarryLimit(Money.Zero);
                var allocated = history.AllocatedIn(j);
                var underfunded = Need.Underfunded(BillNeed.TargetIn(cycle), allocated);
                var k = underfunded + allocated;
                var least = k.IsNegative ? cycle.Target - k : cycle.Target - k * cycle.MonthsLeft;
                var fall = cycle.Counted - least;
                if (cycle.Start <= month) return fall;            // the take is an allocation inside the cycle
                if (bill.Mode == NeedMode.SetAside) return null;   // a later cycle counts no carry
                return reachInto(cycle.Start) <= fall ? null : fall;
            }
            default:
                throw new InvalidOperationException($"No one-pass rule for {need.GetType().Name}; it is judged by the search.");
        }
    }

    /// <summary>
    /// The largest take up to <paramref name="upTo"/> found the slow way: a search over cents, judging every later month on
    /// the history as it would stand after each take (<see cref="NeedHistory.WithAllocationAdded"/>). Exact for any need,
    /// because a later month's Underfunded never falls as the take grows; used only for a need kind with no one-pass rule.
    /// </summary>
    private static Money SearchedTake(Need need, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, YearMonth lastDataMonth, Money upTo)
    {
        var before = new List<Money>();
        for (var m = month.Next; m <= lastDataMonth; m = m.Next) before.Add(need.Underfunded(m, nominatedWeekday, history, history.AllocatedIn(m)));

        bool Leaves(long take)
        {
            var after = history.WithAllocationAdded(month, Money.FromCents(-take));
            var i = 0;
            for (var m = month.Next; m <= lastDataMonth; m = m.Next, i++)
                if (need.Underfunded(m, nominatedWeekday, after, after.AllocatedIn(m)) > before[i]) return false;
            return true;
        }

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
