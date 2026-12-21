using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Needs;

/// <summary>
/// What a leaf category needs (shown as "Needed"). A category has at most one need. The kinds are
/// <see cref="WeeklyNeed"/>, <see cref="FortnightlyNeed"/>, <see cref="MonthlyNeed"/> and <see cref="BillNeed"/> (a need by a date).
/// </summary>
public abstract record Need
{
    private protected Need() { }

    /// <summary>
    /// How much the category needs allocated in the month (SPEC 2.2). It reads only the need as set up and figures
    /// from before the month, so nothing done during the month (a payment, an allocation to the month, a passing
    /// day) changes it.
    /// </summary>
    /// <param name="month">The budget month.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday used to count weeks in a month.</param>
    /// <param name="history">The category's carry-over and allocations, from the engine run for the request.</param>
    public abstract Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history);

    /// <summary>The Plan (averaged) figure at the scale: the annual amount divided by 52, 26, 12 or 1.</summary>
    public abstract Money PlanFigure(Scale scale);

    /// <summary>
    /// The Plan figure at the scale for a month: <see cref="PlanFigure(Scale)"/> for every need but a need by a date that does
    /// not repeat, whose Plan reads its cycle (<see cref="BillNeed.PlanFigure(Scale, YearMonth)"/>). What the read's
    /// <c>planCents</c> and Fund to Plan read.
    /// </summary>
    public virtual Money PlanFigure(Scale scale, YearMonth month) => PlanFigure(scale);

    /// <summary>
    /// <b>What falls due</b> in a period (SPEC 2.3): weekly needs, the amount for each nominated weekday in it;
    /// fortnightly and monthly needs, the weekly shares (<see cref="ScaleMaths.MonthShareInPeriod"/>) of the month's
    /// figure from each month it touches;
    /// a need by a date, the amount for each of its occurrences in it on or after today and its start date. Funded
    /// ahead and the Runway use this. It is never the displayed Week or Fortnight figure, which is what funding the period
    /// adds (<see cref="PeriodFunding.Through"/>).
    /// </summary>
    public abstract Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday);

    /// <summary>
    /// What the month's allocation must reach for the category to hold what the month asks (SPEC 2.2, "Underfunded"):
    /// Needed less the surplus, the counted money carried in beyond what the need asks for, so it is below zero when more
    /// was carried in than the month needs. Funding is judged on what the category holds for the month (carried in plus
    /// allocated), not on the allocation alone (owner, 3 December 2026): money moved out of a category that still holds
    /// its month figure leaves it covered. Top up: the month figure less the carry (floored at zero); set aside: the
    /// month figure; a need by a date: T - Counted(m) when Counted is above T, otherwise Needed, and minus the carry in a
    /// month with no cycle. Like Needed it reads only figures from before the month. The monthly buffer's is <c>BufferFor(m)</c>, signed, and a buffer month below zero
    /// takes no funding at all (<see cref="BufferNeed"/>, <see cref="PeriodFunding"/>).
    /// </summary>
    public abstract Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history);

    /// <summary>
    /// Whether the month takes no funding at all, whatever is allocated: then it is never underfunded and funding a period, to
    /// Needed or to Plan, adds nothing to it; only the owner's own typing raises its allocation. The one place this rule
    /// lives, read by <see cref="Underfunded(YearMonth, DayOfWeek, NeedHistory, Money)"/> and <see cref="PeriodFunding"/>.
    /// False for every need except the monthly buffer in a month whose target is below zero (a long month,
    /// <see cref="BufferNeed"/>); any other need's target below zero is a surplus carried in, which its target rule reads.
    /// </summary>
    public virtual bool TakesNoFunding(YearMonth month, DayOfWeek nominatedWeekday) => false;

    /// <summary>
    /// How much more the month needs allocated: the allocation target less allocated, never below zero, which is Needed less
    /// allocated less the surplus; zero in a month that takes no funding (<see cref="TakesNoFunding"/>). The figure behind
    /// Underfunded, the status, the totals, fund underfunded and the to-Needed funding figures.
    /// </summary>
    public Money Underfunded(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history, Money allocatedInMonth) =>
        TakesNoFunding(month, nominatedWeekday) ? Money.Zero : Underfunded(AllocationTarget(month, nominatedWeekday, history), allocatedInMonth);

    /// <summary>The allocation target less allocated in the month, never below zero.</summary>
    public static Money Underfunded(Money needed, Money allocatedInMonth) => (needed - allocatedInMonth).ClampToZero();

    private protected static Money RequireNotNegative(Money amount, string paramName) =>
        amount.IsNegative ? throw new ArgumentOutOfRangeException(paramName, amount, "A need cannot be negative.") : amount;

    private protected static NeedMode RequireMode(NeedMode mode) =>
        mode is NeedMode.TopUp or NeedMode.SetAside ? mode : throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown need mode.");

    /// <summary>
    /// SPEC 2.2 modes: top up asks for the month's figure less the carry-over (floored at zero both ways); set aside
    /// asks for the whole figure whatever is carried in.
    /// </summary>
    private protected static Money ApplyMode(NeedMode mode, Money monthFigure, Money carryIn) =>
        TargetForMode(mode, monthFigure, carryIn).ClampToZero();

    /// <summary>
    /// The allocation target of a weekly, fortnightly or monthly need: top up, the month's figure less the carry-over
    /// floored at zero, signed (below zero by the surplus); set aside, the whole figure, since carried money never counts.
    /// </summary>
    private protected static Money TargetForMode(NeedMode mode, Money monthFigure, Money carryIn) =>
        mode == NeedMode.TopUp ? monthFigure - carryIn.ClampToZero() : monthFigure;
}

/// <summary>How a need treats money carried in (SPEC 2.2).</summary>
public enum NeedMode
{
    /// <summary>Top up to the figure: money left over counts towards it. The default.</summary>
    TopUp = 0,

    /// <summary>Set aside the whole figure every time, whatever is carried in, so a balance builds over time.</summary>
    SetAside = 1,
}

/// <summary>
/// A set amount each week. The month's figure is the amount times the number of times the nominated weekday
/// falls in the month (4 or 5); <see cref="Mode"/> decides whether the carry-over counts towards it.
/// </summary>
public sealed record WeeklyNeed : Need
{
    /// <summary>Creates the need.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The amount is negative or the mode is unknown.</exception>
    public WeeklyNeed(Money perWeek, NeedMode mode = NeedMode.TopUp)
    {
        PerWeek = RequireNotNegative(perWeek, nameof(perWeek));
        Mode = RequireMode(mode);
    }

    /// <summary>The amount per week.</summary>
    public Money PerWeek { get; }

    /// <summary>Top up (carry-over counts) or set aside (it does not).</summary>
    public NeedMode Mode { get; }

    /// <summary>The month's figure before the mode: the amount for each nominated weekday in the month.</summary>
    public Money MonthFigure(YearMonth month, DayOfWeek nominatedWeekday) => PerWeek * Weekdays.CountInMonth(month, nominatedWeekday);

    /// <inheritdoc />
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        ApplyMode(Mode, MonthFigure(month, nominatedWeekday), Required(history).CarryInto(month));

    /// <inheritdoc />
    public override Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        TargetForMode(Mode, MonthFigure(month, nominatedWeekday), Required(history).CarryInto(month));

    /// <inheritdoc />
    public override Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(PerWeek, new Fraction(52, 1), scale);

    /// <summary>The amount for each nominated weekday in the period.</summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday) =>
        PerWeek * Weekdays.CountInRange(period.Start, period.End, nominatedWeekday);

    internal static NeedHistory Required(NeedHistory history) => history ?? throw new ArgumentNullException(nameof(history));
}

/// <summary>
/// A set amount each fortnight, worth half of it for every week. The month's figure is the amount times the number
/// of times the nominated weekday falls in the month (4 or 5), halved, a half cent rounded up; <see cref="Mode"/>
/// decides whether the carry-over counts towards it.
/// </summary>
public sealed record FortnightlyNeed : Need
{
    /// <summary>Creates the need.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The amount is negative or the mode is unknown.</exception>
    public FortnightlyNeed(Money perFortnight, NeedMode mode = NeedMode.TopUp)
    {
        PerFortnight = RequireNotNegative(perFortnight, nameof(perFortnight));
        Mode = RequireMode(mode);
    }

    /// <summary>The amount per fortnight.</summary>
    public Money PerFortnight { get; }

    /// <summary>Top up (carry-over counts) or set aside (it does not).</summary>
    public NeedMode Mode { get; }

    /// <summary>The month's figure before the mode: half the amount for each nominated weekday in the month, rounded up.</summary>
    public Money MonthFigure(YearMonth month, DayOfWeek nominatedWeekday) =>
        (PerFortnight * Weekdays.CountInMonth(month, nominatedWeekday)).DivideCeiling(2);

    /// <inheritdoc />
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        ApplyMode(Mode, MonthFigure(month, nominatedWeekday), WeeklyNeed.Required(history).CarryInto(month));

    /// <inheritdoc />
    public override Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        TargetForMode(Mode, MonthFigure(month, nominatedWeekday), WeeklyNeed.Required(history).CarryInto(month));

    /// <inheritdoc />
    public override Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(PerFortnight, new Fraction(26, 1), scale);

    /// <summary>
    /// The weekly shares (<see cref="ScaleMaths.MonthShareInPeriod"/>) of each touched month's figure for the nominated
    /// weekdays in the period, so a month's shares add up to its figure exactly.
    /// </summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday)
    {
        var total = Money.Zero;
        for (var month = YearMonth.From(period.Start); month <= YearMonth.From(period.End); month = month.Next)
            total += ScaleMaths.MonthShareInPeriod(MonthFigure(month, nominatedWeekday), month, period, nominatedWeekday);
        return total;
    }
}

/// <summary>A set amount each month; <see cref="Mode"/> decides whether the carry-over counts towards it.</summary>
public sealed record MonthlyNeed : Need
{
    /// <summary>Creates the need.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The amount is negative or the mode is unknown.</exception>
    public MonthlyNeed(Money amount, NeedMode mode = NeedMode.TopUp)
    {
        Amount = RequireNotNegative(amount, nameof(amount));
        Mode = RequireMode(mode);
    }

    /// <summary>The amount per month.</summary>
    public Money Amount { get; }

    /// <summary>Top up (carry-over counts) or set aside (it does not).</summary>
    public NeedMode Mode { get; }

    /// <inheritdoc />
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        ApplyMode(Mode, Amount, WeeklyNeed.Required(history).CarryInto(month));

    /// <inheritdoc />
    public override Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        TargetForMode(Mode, Amount, WeeklyNeed.Required(history).CarryInto(month));

    /// <inheritdoc />
    public override Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(Amount, new Fraction(12, 1), scale);

    /// <summary>The amount's weekly shares for the nominated weekdays in the period, from each month it touches.</summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday)
    {
        var total = Money.Zero;
        for (var month = YearMonth.From(period.Start); month <= YearMonth.From(period.End); month = month.Next)
            total += ScaleMaths.MonthShareInPeriod(Amount, month, period, nominatedWeekday);
        return total;
    }
}

/// <summary>
/// One cycle of a need by a date, as seen from a month (SPEC 2.2). The months, the due date, the due count, the
/// target and Past come from the schedule and start date alone; the money comes from the history when one is given.
/// </summary>
/// <param name="Start">S: the month after the month of the occurrence before <paramref name="Due"/>, never later than E.</param>
/// <param name="End">E: the month of <paramref name="Due"/>.</param>
/// <param name="Due">The first counting occurrence on or after the later of the month's first day and the start date.</param>
/// <param name="DueCount">The counting occurrences in E.</param>
/// <param name="Target">T: the amount times <paramref name="DueCount"/>.</param>
/// <param name="MonthsLeft">E - m + 1, the month viewed included.</param>
/// <param name="Past">The cycle's counting occurrences dated before today (<c>dueFrom</c>).</param>
public sealed record BillCycle(YearMonth Start, YearMonth End, DateOnly Due, int DueCount, Money Target, int MonthsLeft, int Past)
{
    /// <summary>
    /// D, the half-way date (owner, 21 December 2026): for top up, a need that repeats and a cycle of more than one month only,
    /// the occurrence before <paramref name="Due"/> plus half the days to it, rounded down, never before S's first day; null
    /// otherwise. Up to its month Counted is the carry into the month; after it, <see cref="HalfWayBalance"/> plus the
    /// allocations since (SPEC 2.2).
    /// </summary>
    public DateOnly? HalfWay { get; init; }

    /// <summary>
    /// X, the line's balance on the half-way date: max(0, the carry into its month + that month's allocation + the line's
    /// activity there dated before it). Set only for a month after the half-way date's month; null otherwise.
    /// </summary>
    public Money? HalfWayBalance { get; init; }

    /// <summary>C: the Available carried into S, floored at zero, whatever the mode. Zero without a history.</summary>
    public Money CarryIntoStart { get; init; }

    /// <summary>A(m-1): the line's allocations from S to the month before m. Zero without a history.</summary>
    public Money AllocatedBefore { get; init; }

    /// <summary>The line's allocation in the month viewed. Zero without a history.</summary>
    public Money AllocatedInMonth { get; init; }

    /// <summary>
    /// Counted(m): with a half-way date, the carry into m up to the date's month and <see cref="HalfWayBalance"/> plus the
    /// allocations since after it; otherwise C where the mode counts it (top up), plus <see cref="AllocatedBefore"/>.
    /// </summary>
    public Money Counted { get; init; }

    /// <summary>
    /// Assigned(m): <see cref="Counted"/> plus the month's own allocation. A display figure only (the explain panel);
    /// it never feeds the month's figure, Underfunded, the status or covering money, and it is not capped at the target.
    /// </summary>
    public Money Assigned => Counted + AllocatedInMonth;
}

/// <summary>
/// A need by a date: an amount a category needs by each date of a schedule ("Netflix needs 28.00 by the 15th").
/// Set aside is judged by what has been allocated towards it; top up by the money on its line, turning on the half-way date
/// of a cycle of more than one month (owner, 21 December 2026). It is never linked to a transaction (SPEC 2.2, 4.15). The
/// owner never sees the word "bill".
/// </summary>
public sealed record BillNeed : Need
{
    /// <summary>Creates the need.</summary>
    /// <param name="amount">The amount needed by each date.</param>
    /// <param name="schedule">The dates.</param>
    /// <param name="startDate">The first date that counts; nothing before it is ever asked for.</param>
    /// <param name="dueFrom">Today: what is still to come (<see cref="NextDue"/>, <see cref="DueInPeriod"/>, covering money) counts from it. The month's figure never reads it.</param>
    /// <param name="mode">Top up (money carried into a cycle counts) or set aside ("add every month").</param>
    /// <param name="saveFrom">For a need that does not repeat (a <see cref="Once"/> schedule) only, and required with it: the
    /// month saving starts. Its cycle runs from the earlier of this month and the due month to the due month (SPEC 2.2).</param>
    /// <exception cref="ArgumentException">The amount is negative, the schedule is missing, the mode is unknown, or a save-from
    /// month is given with a schedule that repeats, missing with one that does not, or not a valid month.</exception>
    public BillNeed(Money amount, Schedule schedule, DateOnly startDate, DateOnly dueFrom, NeedMode mode = NeedMode.TopUp, YearMonth? saveFrom = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (schedule.Pattern is Once)
        {
            if (saveFrom is not { } from) throw new ArgumentException("A need by a date that does not repeat needs the month saving starts.", nameof(saveFrom));
            if (from == default) throw new ArgumentException("The save-from month is not a valid month.", nameof(saveFrom));
        }
        else if (saveFrom is not null)
        {
            throw new ArgumentException("Only a need by a date that does not repeat takes a save-from month.", nameof(saveFrom));
        }
        SaveFrom = saveFrom;
        Amount = RequireNotNegative(amount, nameof(amount));
        Schedule = schedule;
        StartDate = startDate;
        DueFrom = dueFrom;
        Mode = RequireMode(mode);
    }

    /// <summary>The amount needed by each date.</summary>
    public Money Amount { get; }

    /// <summary>The dates.</summary>
    public Schedule Schedule { get; }

    /// <summary>The first date that counts.</summary>
    public DateOnly StartDate { get; }

    /// <summary>Today, for what is still to come.</summary>
    public DateOnly DueFrom { get; }

    /// <summary>Top up or set aside.</summary>
    public NeedMode Mode { get; }

    /// <summary>The month saving starts, for a need that does not repeat; null for one that repeats.</summary>
    public YearMonth? SaveFrom { get; }

    /// <summary>The month's cycle from the schedule alone (no money), or null when the month is in no cycle.</summary>
    public BillCycle? CycleFor(YearMonth month)
    {
        if (month == default) throw new ArgumentException("The month is not a valid month.", nameof(month));
        if (Schedule.NextOnOrAfter(Later(month.First, StartDate)) is not { } due) return null;
        var end = YearMonth.From(due);
        // A one-off saves from its save-from month, never later than its due month; a repeating need from the month after
        // the occurrence before.
        var previous = SaveFrom is null ? Schedule.PreviousBefore(due) : null;
        var start = SaveFrom is { } saveFrom ? (saveFrom < end ? saveFrom : end)
            : previous is { } before && YearMonth.From(before) < end
            ? YearMonth.From(before).Next
            : end;
        if (start > month) return null;
        // Every counting date of the cycle is in E, from due on (nothing falls between the previous date and due).
        int dueCount = Schedule.Occurrences(due, end.Last).Count();
        int past = DueFrom > due ? Schedule.Occurrences(due, Earlier(end.Last, DueFrom.AddDays(-1))).Count() : 0;
        return new BillCycle(start, end, due, dueCount, Amount * dueCount, end - month + 1, past) { HalfWay = HalfWayDate(start, end, due, previous) };
    }

    /// <summary>
    /// The half-way date (SPEC 2.2): top up, a need that repeats, a cycle of more than one month; the previous occurrence plus
    /// half the days to <paramref name="due"/>, rounded down, never before S's first day. Null otherwise, so a cycle of one month
    /// keeps the 1 December 2026 rule exactly.
    /// </summary>
    private DateOnly? HalfWayDate(YearMonth start, YearMonth end, DateOnly due, DateOnly? before)
    {
        if (Mode != NeedMode.TopUp || SaveFrom is not null || start >= end || before is not { } previous) return null;
        var half = previous.AddDays((due.DayNumber - previous.DayNumber) / 2);
        return half < start.First ? start.First : half;
    }

    /// <summary>X: the line's balance on the half-way date, floored at zero as every carry is.</summary>
    private static Money BalanceOn(DateOnly halfWay, NeedHistory history)
    {
        var month = YearMonth.From(halfWay);
        return (history.CarryInto(month) + history.AllocatedIn(month) + history.ActivityBefore(halfWay)).ClampToZero();
    }

    /// <summary>The month's cycle with its money from the history, or null when the month is in no cycle.</summary>
    public BillCycle? CycleFor(YearMonth month, NeedHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (CycleFor(month) is not { } cycle) return null;
        var carry = history.CarryInto(cycle.Start);
        var before = history.AllocatedFrom(cycle.Start, month.Previous);
        Money counted;
        Money? balance = null;
        if (cycle.HalfWay is { } halfWay)
        {
            // The half-way date (owner, 21 December 2026): up to its month what the line holds when the month begins, after it
            // the balance on the date plus what was allocated since.
            var turn = YearMonth.From(halfWay);
            if (month <= turn) counted = history.CarryInto(month);
            else
            {
                balance = BalanceOn(halfWay, history);
                counted = balance.Value + history.AllocatedFrom(turn.Next, month.Previous);
            }
        }
        else counted = (Mode == NeedMode.TopUp ? carry : Money.Zero) + before;
        return cycle with
        {
            CarryIntoStart = carry,
            AllocatedBefore = before,
            AllocatedInMonth = history.AllocatedIn(month),
            Counted = counted,
            HalfWayBalance = balance,
        };
    }

    /// <summary>max(0, ceiling((T - Counted(m)) / months left)), or zero when the month is in no cycle.</summary>
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) =>
        CycleFor(month, history) is { } c ? NeededIn(c) : Money.Zero;

    /// <summary>The month's Needed from its cycle with money: max(0, ceiling((T - Counted(m)) / months left)).</summary>
    private static Money NeededIn(BillCycle c) => NeededIn(c, c.MonthsLeft);

    /// <summary>As <see cref="NeededIn(BillCycle)"/> with <paramref name="monthsLeft"/> months left in the cycle.</summary>
    private static Money NeededIn(BillCycle c, int monthsLeft) => (c.Target - c.Counted).ClampToZero().DivideCeiling(monthsLeft);

    /// <summary>The allocation target from the month's cycle with money (<see cref="AllocationTarget"/> when there is a cycle).</summary>
    internal static Money TargetIn(BillCycle c) => TargetIn(c, c.MonthsLeft);

    /// <summary>
    /// The allocation target of cycle <paramref name="c"/>'s month with <paramref name="monthsLeft"/> months left, read with
    /// the cycle's Counted: <see cref="TargetIn(BillCycle)"/> for that month when the cycle allocates nothing between the two
    /// months (spare's judging of a stretch of months with no data).
    /// </summary>
    internal static Money TargetIn(BillCycle c, int monthsLeft) => c.Counted > c.Target ? c.Target - c.Counted : NeededIn(c, monthsLeft);

    /// <summary>
    /// Needed less the surplus max(0, Counted(m) - T): T - Counted(m) when the cycle is over-covered (below zero), otherwise
    /// Needed. With no cycle (before the start date) the need asks for nothing, so everything
    /// carried in is surplus, in either mode: minus the carry into the month (floored at zero). It never reads the month's
    /// own allocation.
    /// </summary>
    public override Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (CycleFor(month, history) is not { } c) return -history.CarryInto(month);
        // The cycle is built once and read for both branches.
        return TargetIn(c);
    }

    /// <summary>
    /// The amount times the dates a year at the scale. Zero for a need that does not repeat (its Plan reads the month,
    /// <see cref="PlanFigure(Scale, YearMonth)"/>).
    /// </summary>
    public override Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(Amount, Schedule.OccurrencesPerYear, scale);

    /// <summary>
    /// A repeating need's Plan is the same in every month. A need that does not repeat: in a month of its cycle (S to E) the
    /// target spread evenly over the cycle, ceiling(T / (E - S + 1)), at the scale as a monthly amount (x 12 / 52 at the
    /// week); in any other month zero (SPEC 2.3). The catching up of a cycle set up late is Needed's, never the Plan's.
    /// </summary>
    public override Money PlanFigure(Scale scale, YearMonth month)
    {
        if (SaveFrom is null) return PlanFigure(scale);
        if (CycleFor(month) is not { } cycle) return Money.Zero;
        var monthFigure = cycle.Target.DivideCeiling(cycle.End - cycle.Start + 1);
        return ScaleMaths.PlanFigure(monthFigure, new Fraction(12, 1), scale);
    }

    /// <summary>The first counting occurrence on or after the later of today and the start date, or null.</summary>
    public DateOnly? NextDue() => Schedule.NextOnOrAfter(Later(DueFrom, StartDate));

    /// <summary>The amount times the counting occurrences in the period on or after today.</summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday)
    {
        var from = Later(Later(period.Start, DueFrom), StartDate);
        return from > period.End ? Money.Zero : Amount * Schedule.Occurrences(from, period.End).Count();
    }

    /// <summary>
    /// The amount times the counting occurrences in the period (on or after the start date), today playing no part. Only
    /// for funding a period (SPEC 2.3), whose month figure counts every date in the month whether or not it has passed.
    /// </summary>
    public Money DueOnDatesIn(DatePeriod period)
    {
        var from = Later(period.Start, StartDate);
        return from > period.End ? Money.Zero : Amount * Schedule.Occurrences(from, period.End).Count();
    }

    /// <summary>
    /// What is held towards the current cycle, less what fell due in it before today (SPEC 2.2). If today's month is in the
    /// cycle of <see cref="NextDue"/>: with a half-way date (top up, a repeating cycle of more than one month), before it the
    /// line's positive Available now, from it max(0, the balance on the date + the allocations after its month through today's
    /// month - amount x Past); otherwise max(0, C + A(S..today's month) - amount x Past), C counted in both modes. Outside such
    /// a cycle the line's positive Available now. With <paramref name="stripDate"/> (the coming-up strip only)
    /// the money for that one date: the line's allocations already made to the months after today's month up to the
    /// date's month are added; a date in today's month gets no extra.
    /// </summary>
    /// <param name="history">The category's history; it must cover S of today's cycle to the strip date's month.</param>
    /// <param name="availableNow">The line's Available in today's month.</param>
    /// <param name="stripDate">Only for the strip's <c>covered</c> flag: the date being judged. Funded ahead and the Runway pass none.</param>
    public Money CoveringMoney(NeedHistory history, Money availableNow, DateOnly? stripDate = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        var today = YearMonth.From(DueFrom);
        var next = NextDue();
        var money = availableNow.ClampToZero();
        if (next is { } nextDue && CycleFor(today, history) is { } c && YearMonth.From(nextDue) == c.End)
        {
            if (c.HalfWay is not { } halfWay)
                money = (c.CarryIntoStart + c.AllocatedBefore + c.AllocatedInMonth - Amount * c.Past).ClampToZero();
            // Before the half-way date, the line's Available now, so a late payment shows the day it lands (owner, 21 December
            // 2026); from it, the money the month figures count after its month.
            else if (DueFrom >= halfWay)
                money = (BalanceOn(halfWay, history) + history.AllocatedFrom(YearMonth.From(halfWay).Next, today) - Amount * c.Past).ClampToZero();
        }
        if (stripDate is { } date && YearMonth.From(date) > today)
            money += history.AllocatedFrom(today.Next, YearMonth.From(date));
        return money;
    }

    private static DateOnly Later(DateOnly a, DateOnly b) => a >= b ? a : b;
    private static DateOnly Earlier(DateOnly a, DateOnly b) => a <= b ? a : b;
}
