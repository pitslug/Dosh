namespace Budgeting.Engine.Needs;

/// <summary>What funding a period adds to one month (SPEC 2.3, "Funding a period"): zero or more.</summary>
/// <param name="Month">The month whose allocation is raised.</param>
/// <param name="Add">How much is added to it, never negative.</param>
public readonly record struct PeriodPart(YearMonth Month, Money Add);

/// <summary>
/// "Fund this week", "Fund this fortnight" or "Fund this month" (SPEC 2.3): what to add to each month so a need is funded
/// through a date. For each month m from the first month to the month of the date, target(m) = min(Needed(m),
/// max(share(m), due(m))) and add(m) = max(0, target(m) - allocated in m), where share(m) is Needed(m)'s weekly shares
/// from m's first day through the date (or m's last day) and due(m) is what falls due in that span, today playing no
/// part. A later month reads the history as it stands after the earlier months' adds.
/// </summary>
public static class PeriodFunding
{
    /// <summary>The parts, one per month from <paramref name="firstMonth"/> to the month of <paramref name="through"/>, in order.</summary>
    /// <param name="need">The category's need.</param>
    /// <param name="history">The category's history; it must cover every month funded and carry Available figures.</param>
    /// <param name="firstMonth">The first month funded (the month viewed); nothing before it is ever funded.</param>
    /// <param name="through">The last day funded; on or after <paramref name="firstMonth"/>'s first day.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <exception cref="ArgumentException">The funding date is before the first month.</exception>
    public static IReadOnlyList<PeriodPart> Through(Need need, NeedHistory history, YearMonth firstMonth, DateOnly through, DayOfWeek nominatedWeekday)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(history);
        if (firstMonth == default) throw new ArgumentException("The month is not a valid month.", nameof(firstMonth));
        if (through < firstMonth.First) throw new ArgumentException("The funding date is before the first month funded.", nameof(through));
        Scheduling.Weekdays.ValidateWeekday(nominatedWeekday, nameof(nominatedWeekday));

        var parts = new List<PeriodPart>();
        for (var month = firstMonth; month <= YearMonth.From(through); month = month.Next)
        {
            var needed = need.NeededForMonth(month, nominatedWeekday, history);
            var span = new DatePeriod(month.First, through < month.Last ? through : month.Last);
            var share = ScaleMaths.MonthShareInPeriod(needed, month, span, nominatedWeekday);
            // A need by a date counts every date of the month in the span, passed or not, as the month's Needed does.
            var due = need is BillNeed bill ? bill.DueOnDatesIn(span) : need.DueInPeriod(span, nominatedWeekday);
            var target = Money.Min(needed, Money.Max(share, due));
            var add = (target - history.AllocatedIn(month)).ClampToZero();
            parts.Add(new PeriodPart(month, add));
            // The next month reads the history as it will stand after this add (its carry follows the Available).
            if (!add.IsZero && month < YearMonth.From(through)) history = history.WithAllocationAdded(month, add);
        }
        return parts;
    }
}
