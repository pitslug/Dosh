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
    /// cycle, Counted falls by what the take removes at the month it is read from, its own base (SPEC 2.2, the half-way date of
    /// 21 December 2026). With a half-way date D (top up, a repeating cycle of more than one month) in month M: for j up to M,
    /// Counted is the carry into j, which falls by d(j); for j after M it is the balance on D (floored) plus the allocations
    /// after M, which falls by the take when M is before the month, by min(t, balance) when M is the month, and by
    /// min(d(M), balance) when M is later (P read at M, never at S). With no half-way date, Counted falls by the take itself
    /// when the cycle began on or before the month (the take is an allocation inside it), by d(S) when it began later in top
    /// up, and not at all when it began later in set aside. The target T - Counted (over-covered) or
    /// ceiling((T - Counted) / months left) only rises as Counted falls, so Underfunded stays put while Counted stays at or
    /// above C*, the least Counted giving a target of at most Underfunded + allocated: T - K when that K is below zero,
    /// otherwise T - K x months left. The month allows a fall of Counted - C*, unless the most the take can remove is no
    /// more than that.</item>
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
            // month. A need by a date is judged by its cycles (BillStretchLimit).
            var end = history.StretchEnd(j);
            if (end > lastDataMonth) end = lastDataMonth;
            if (end <= j) continue;
            var inStretch = need switch
            {
                BillNeed bill => BillStretchLimit(bill, j.Next, end, month, nominatedWeekday, history, lowest, ReachInto),
                MonthlyNeed => null,
                _ => LimitIn(need, MostWeekdays(j.Next, end, nominatedWeekday), month, nominatedWeekday, history, lowest, ReachInto),
            };
            if (inStretch is { } most && most < largest)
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
                return bill.CycleFor(j, history) is { } cycle
                    ? BillLimit(bill, cycle, j, cycle.MonthsLeft, history.AllocatedIn(j), month, reachInto)
                    : CarryLimit(Money.Zero);
            default:
                throw new InvalidOperationException($"No one-pass rule for {need.GetType().Name}; it is judged by the search.");
        }
    }

    /// <summary>
    /// L for month <paramref name="j"/> of a need by a date's <paramref name="cycle"/> with <paramref name="monthsLeft"/> months
    /// left in it and <paramref name="allocated"/> allocated in it, read with the cycle's Counted for j (its own base, SPEC 2.2);
    /// null when no take raises its Underfunded. <paramref name="reachInto"/> is read only for a month after the viewed one.
    /// </summary>
    private static Money? BillLimit(BillNeed bill, BillCycle cycle, YearMonth j, int monthsLeft, Money allocated, YearMonth month, Func<YearMonth, Money> reachInto)
    {
        var underfunded = Need.Underfunded(BillNeed.TargetIn(cycle, monthsLeft), allocated);
        var k = underfunded + allocated;
        var least = k.IsNegative ? cycle.Target - k : cycle.Target - k * monthsLeft;
        var fall = cycle.Counted - least;
        // The most a take can remove from Counted (null: the take itself, so any take), read at the month Counted starts from.
        Money? most;
        if (cycle.HalfWay is { } halfWay)
        {
            var turn = YearMonth.From(halfWay);
            if (j <= turn) most = reachInto(j);                    // the carry into j
            else if (turn < month) most = null;                    // the take is one of the allocations after the turn
            else
            {
                var balance = cycle.HalfWayBalance ?? throw new InvalidOperationException("A month after the half-way date's month has no balance on it.");
                most = turn == month ? balance : Money.Min(reachInto(turn), balance);
            }
        }
        else if (cycle.Start <= month) most = null;               // the take is an allocation inside the cycle
        else if (bill.Mode == NeedMode.SetAside) return null;     // a later cycle counts no carry
        else most = reachInto(cycle.Start);
        return most is { } m && m <= fall ? null : fall;
    }

    /// <summary>
    /// The least L over the months <paramref name="from"/> to <paramref name="to"/> of one stretch of months with no data (its
    /// first month excluded, which the caller judges) for a need by a date, or null when none limits the take; the same figure
    /// as judging every month (<c>SpareBillStretchTests</c> against a history read month by month), looking up only a few
    /// cycles, so a far-dated row costs nothing more. Every month of the stretch carries in the same C and allocates nothing,
    /// and P stays at <paramref name="reach"/>, so a month's L depends only on its cycle and the months left in it:
    /// <list type="bullet">
    /// <item>A month in no cycle: its slack is C, and P is never more, so it never limits. Such months lie before the first
    /// cycle or after the last date; the first and last months are judged when they are in no cycle, as a check.</item>
    /// <item>Within one cycle Counted stays put (nothing is allocated or spent between its months), so its months are judged
    /// with the cycle's figures and each month's months left (<see cref="BillLimit"/>); a cycle with a half-way date in the
    /// stretch is read once on each side of the date's month, since the months up to it count the stretch's carry and those
    /// after it the balance on the date (SPEC 2.2), each with its own fall. That is done for the cycle holding the first month
    /// (its start may be before the stretch, or before the viewed month) and for the one the stretch's end cuts off.</item>
    /// <item>Every other cycle lies whole in the stretch and starts after the viewed month and in the stretch. In set aside
    /// none limits. In top up its Counted is C in every month (with a half-way date, the balance on it is C too, floored as C
    /// is) and, in its due month (one month left), L is max(0, C - T) unless P, no more than C in the stretch, is no more
    /// than that; no earlier month of it allows less (a month's Needed is rounded up, which only leaves more to take). That
    /// never rises as T does, and T is the amount times the dates in the due month, so the due month with the most dates
    /// allows the least and is the only one judged. The dates are walked once, reading nothing from the history, stopping at
    /// the first due month in set aside and at a month whose dates ask for at least C (it allows the least any cycle can).</item>
    /// </list>
    /// </summary>
    private static Money? BillStretchLimit(BillNeed bill, YearMonth from, YearMonth to, YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, Money reach, Func<YearMonth, Money> reachInto)
    {
        Money? least = null;
        void Take(Money? limit)
        {
            if (limit is { } l && (least is not { } known || l < known)) least = l;
        }
        bool NothingLeft() => least is { } l && !l.IsPositive;
        // Every month of the stretch allocates what its first month does: nothing.
        var allocated = history.AllocatedIn(from);
        void TakeCycle(BillCycle c, YearMonth first, YearMonth last)
        {
            // Within one cycle Counted stays put in a stretch, except across a half-way date's month: the months up to it count
            // the stretch's carry, those after it the balance on the date plus the allocations since. Each part is read once,
            // at its own first month, so a cycle whose turn lies before the stretch takes its fall at the turn (SPEC 2.4).
            var parts = new List<(BillCycle Cycle, YearMonth First, YearMonth Last)>();
            if (c.HalfWay is { } halfWay && YearMonth.From(halfWay) is var turn && first <= turn && turn < last)
            {
                parts.Add((bill.CycleFor(first, history)!, first, turn));
                parts.Add((bill.CycleFor(turn.Next, history)!, turn.Next, last));
            }
            else parts.Add((c.HalfWay is null ? c : bill.CycleFor(first, history)!, first, last));
            foreach (var (part, from, to) in parts)
                for (var m = from; m <= to && !NothingLeft(); m = m.Next)
                    Take(BillLimit(bill, part, m, part.End - m + 1, allocated, month, reachInto));
        }

        var cycleStart = from;
        if (bill.CycleFor(from, history) is not { } cycle)
        {
            Take(LimitIn(bill, from, month, nominatedWeekday, history, reach, reachInto));
            var fromDay = from.First > bill.StartDate ? from.First : bill.StartDate;
            if (bill.Schedule.NextOnOrAfter(fromDay) is not { } nextDue || bill.CycleFor(YearMonth.From(nextDue)) is not { } next || next.Start > to)
                return least;
            cycleStart = next.Start;
            cycle = bill.CycleFor(cycleStart, history) ?? throw new InvalidOperationException("A cycle's first month is in no cycle.");
        }
        TakeCycle(cycle, cycleStart, cycle.End < to ? cycle.End : to);
        if (cycle.End >= to || NothingLeft()) return least;

        // The whole cycles after it: the due month with the most dates.
        var carry = history.CarryInto(from);
        YearMonth? most = null;
        var mostDates = 0;
        YearMonth current = default;
        var dates = 0;
        foreach (var date in bill.Schedule.Occurrences(cycle.End.Next.First, to.Last))
        {
            var m = YearMonth.From(date);
            if (m != current) (current, dates) = (m, 0);
            if (++dates <= mostDates) continue;
            (most, mostDates) = (m, dates);
            if (bill.Mode == NeedMode.SetAside || bill.Amount * dates >= carry) break;
        }
        if (most is { } dueMonth) Take(LimitIn(bill, dueMonth, month, nominatedWeekday, history, reach, reachInto));

        // The cycle the stretch's end cuts off, or the months after the last date.
        if (NothingLeft()) return least;
        if (bill.CycleFor(to, history) is not { } cut) Take(LimitIn(bill, to, month, nominatedWeekday, history, reach, reachInto));
        else if (cut.End > to) TakeCycle(cut, cut.Start, to);
        return least;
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
