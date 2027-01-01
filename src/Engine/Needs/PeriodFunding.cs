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
    /// <param name="snoozed">Whether a month is snoozed: it is given nothing, and a later month reads the history without it.</param>
    /// <exception cref="ArgumentException">The funding date is before the first month.</exception>
    public static IReadOnlyList<PeriodPart> Through(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday,
        Func<YearMonth, bool>? snoozed = null) =>
        Run(need, history, firstMonth, through, nominatedWeekday, snoozed, (month, span, h) =>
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
    /// Fund to Plan through a date (SPEC 2.3). For a weekly, fortnightly or monthly need, with P the Plan month figure for
    /// funding (<see cref="PlanMonthForFunding"/>: the annual amount / 12, rounded up for a weekly or fortnightly need) and the surplus the money held beyond the whole month's Need
    /// (Needed less the allocation target: for top up the carry above the month figure, for set aside zero), the month aims
    /// at L = P - surplus (owner, 3 December 2026). With no surplus, target(m) is P in weekly shares through the date, so
    /// carry within the month figure is never taken off and the months average out over the year; never capped by Needed.
    /// With a surplus, L below zero is the target as a whole whatever the period; otherwise target(m) = min(P's shares, L),
    /// so the presses add up to L. Both read only figures fixed before the month, so a second press adds nothing. For a
    /// need by a date it is exactly <see cref="Through"/>: Needed already spreads a date over its cycle and catches up.
    /// </summary>
    /// <inheritdoc cref="Through" path="/param"/>
    public static IReadOnlyList<PeriodPart> PlanThrough(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday) =>
        need is BillNeed
            ? Through(need, history, firstMonth, through, nominatedWeekday)
            : Run(need, history, firstMonth, through, nominatedWeekday, null, (month, span, h) =>
            {
                var plan = PlanMonthForFunding(need, month);
                var shares = ScaleMaths.MonthShareInPeriod(plan, month, span, nominatedWeekday);
                // The monthly buffer has a Plan of zero and its own funding rule; it reads no surplus.
                if (need is BufferNeed) return shares;
                var surplus = need.NeededForMonth(month, nominatedWeekday, h) - need.AllocationTarget(month, nominatedWeekday, h);
                // For clarity only: the surplus is never below zero, and at zero the lines below give the shares anyway.
                if (!surplus.IsPositive) return shares;
                var aim = plan - surplus;
                return aim.IsNegative ? aim : Money.Min(shares, aim);
            });

    /// <summary>
    /// P, the Plan month figure for funding (owner, 3 December 2026): for a weekly or fortnightly need the annual amount / 12
    /// rounded up to the cent (108.34 for 25.00 a week, where Plan mode shows 108.33), so a year funded to Plan ends a few
    /// cents over instead of a cent short; for any other need its Plan month figure as shown (zero for the monthly buffer).
    /// It is what Fund to Plan funds to for a weekly, fortnightly or monthly need (<see cref="PlanThrough"/>); for a need by a
    /// date Fund to Plan is Fund to Needed, so this is only its Plan figure. Only funding and the read's
    /// <c>planFundCents</c> read it: the Plan figure shown, Needed and the monthly buffer keep <see cref="Need.PlanFigure(Scale)"/>.
    /// The month matters only to a need by a date that does not repeat, whose Plan is its cycle's share in the month.
    /// </summary>
    public static Money PlanMonthForFunding(Need need, YearMonth month) => need switch
    {
        WeeklyNeed weekly => (weekly.PerWeek * 52).DivideCeiling(12),
        FortnightlyNeed fortnightly => (fortnightly.PerFortnight * 26).DivideCeiling(12),
        _ => need.PlanFigure(Scale.Month, month),
    };

    private static IReadOnlyList<PeriodPart> Run(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday,
        Func<YearMonth, bool>? snoozed, Func<YearMonth, DatePeriod, NeedHistory, Money> target)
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
            // A month that takes no funding (a monthly buffer's long month, Need.TakesNoFunding) gets nothing, to Needed or to
            // Plan. Any other target below zero is a surplus carried in, which the target rule itself reads.
            var add = snoozed?.Invoke(month) == true || need.TakesNoFunding(month, nominatedWeekday)
                ? Money.Zero
                : (target(month, span, history) - history.AllocatedIn(month)).ClampToZero();
            parts.Add(new PeriodPart(month, add));
            // The next month reads the history as it will stand after this add (its carry follows the Available).
            if (!add.IsZero && month < last) history = history.WithAllocationAdded(month, add);
        }
        return parts;
    }
}
