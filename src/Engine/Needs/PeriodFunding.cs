namespace Budgeting.Engine.Needs;

/// <summary>What funding a period adds to one month (SPEC 2.3, "Funding a period"): zero or more.</summary>
/// <param name="Month">The month whose allocation is raised.</param>
/// <param name="Add">How much is added to it, never negative.</param>
public readonly record struct PeriodPart(YearMonth Month, Money Add);

/// <summary>
/// "Fund this week", "Fund this fortnight" or "Fund this month", and Fund to Plan, through a date (SPEC 2.3). For each
/// month m from the first month to the month of the date, add(m) = max(0, target(m) - allocated in m), where the target
/// is the month's figure in weekly shares from m's first day through the date (or m's last day). A later month reads the
/// history as it stands after the earlier months' adds.
/// </summary>
public static class PeriodFunding
{
    /// <summary>
    /// Fund to Needed through a date. target(m) = share(m), Needed(m)'s weekly shares through the date; for a need by a
    /// date, min(Needed(m), max(share(m), due(m))), where due(m) is what falls due in the span, today playing no part.
    /// Needed here is the need's allocation target (<see cref="Need.AllocationTarget"/>); when it is below zero (a surplus
    /// carried in) target(m) is the whole target, so the add is at most what was taken out beyond the surplus.
    /// </summary>
    /// <param name="need">The category's need.</param>
    /// <param name="history">The category's history; it must cover every month funded and carry Available figures.</param>
    /// <param name="firstMonth">The first month funded (the month viewed); nothing before it is ever funded.</param>
    /// <param name="through">The last day funded; on or after <paramref name="firstMonth"/>'s first day.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <exception cref="ArgumentException">The funding date is before the first month.</exception>
    public static IReadOnlyList<PeriodPart> Through(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday) =>
        Run(need, history, firstMonth, through, nominatedWeekday, (month, span, h) =>
        {
            var needed = need.AllocationTarget(month, nominatedWeekday, h);
            // A target below zero means more was carried in than the month asks: whatever the period, the month is funded
            // only up to the target as a whole, so it adds exactly what was taken out beyond the surplus (SPEC 2.3).
            if (needed.IsNegative) return needed;
            var share = ScaleMaths.MonthShareInPeriod(needed, month, span, nominatedWeekday);
            // Only a need by a date is covered in full in the period holding its date; every other kind spreads, so money
            // carried in is spread over the weeks too (owner, 2 December 2026).
            return need is BillNeed bill ? Money.Min(needed, Money.Max(share, bill.DueOnDatesIn(span))) : share;
        });

    /// <summary>
    /// Fund to Plan through a date (SPEC 2.3). For a weekly, fortnightly or monthly need, target(m) = the Plan figure at the
    /// Month scale (the annual amount / 12, as Plan mode shows it) in weekly shares through the date: never reduced by money
    /// carried in, so the months average out over the year, and never capped by Needed. For a need by a date it is exactly
    /// <see cref="Through"/>: Needed already spreads a date over its cycle and catches up.
    /// </summary>
    /// <inheritdoc cref="Through" path="/param"/>
    public static IReadOnlyList<PeriodPart> PlanThrough(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday) =>
        need is BillNeed
            ? Through(need, history, firstMonth, through, nominatedWeekday)
            : Run(need, history, firstMonth, through, nominatedWeekday, (month, span, _) =>
                ScaleMaths.MonthShareInPeriod(need.PlanFigure(Scale.Month), month, span, nominatedWeekday));

    private static IReadOnlyList<PeriodPart> Run(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday,
        Func<YearMonth, DatePeriod, NeedHistory, Money> target)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(history);
        if (firstMonth == default) throw new ArgumentException("The month is not a valid month.", nameof(firstMonth));
        if (through < firstMonth.First) throw new ArgumentException("The funding date is before the first month funded.", nameof(through));
        Scheduling.Weekdays.ValidateWeekday(nominatedWeekday, nameof(nominatedWeekday));

        var parts = new List<PeriodPart>();
        var last = YearMonth.From(through);
        for (var month = firstMonth; month <= last; month = month.Next)
        {
            var span = new DatePeriod(month.First, through < month.Last ? through : month.Last);
            // A monthly buffer month whose target is below zero (a long month) takes no funding, to Needed or to Plan: only
            // the owner's own typing raises that allocation. Any other need's target below zero is a surplus carried in,
            // which the target rule itself reads.
            var add = need is BufferNeed buffer && buffer.BufferFor(month, nominatedWeekday).IsNegative
                ? Money.Zero
                : (target(month, span, history) - history.AllocatedIn(month)).ClampToZero();
            parts.Add(new PeriodPart(month, add));
            // The next month reads the history as it will stand after this add (its carry follows the Available).
            if (!add.IsZero && month < last) history = history.WithAllocationAdded(month, add);
        }
        return parts;
    }
}
