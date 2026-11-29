using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Needs;

/// <summary>
/// What a leaf category needs (shown as "Needed"). A category has at most one need. The kinds are
/// <see cref="WeeklyNeed"/>, <see cref="MonthlyNeed"/> and <see cref="BillNeed"/>.
/// </summary>
public abstract record Need
{
    private protected Need() { }

    /// <summary>
    /// How much the category needs allocated in the month.
    /// </summary>
    /// <param name="month">The budget month.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday used to count weeks in a month.</param>
    /// <param name="carryIn">
    /// The category's carry-over into the month. Negative is treated as zero. Bills and top-up needs subtract it;
    /// set-aside needs ignore it.
    /// </param>
    /// <remarks>
    /// For a bill, both the carry-over and the bill's paid-through date must be as they stood when the month
    /// began (SPEC 2.2), so nothing done during the month changes the month's figure.
    /// </remarks>
    public abstract Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, Money carryIn);

    /// <summary>
    /// What is owed for occurrences dated before the given date that have not been paid. Zero for every need
    /// except a bill. Funded ahead charges this in its first week.
    /// </summary>
    public virtual Money OverdueBefore(DateOnly date) => Money.Zero;

    /// <summary>The Plan (averaged) figure at the scale: the annual amount divided by 52, 26, 12 or 1.</summary>
    public abstract Money PlanFigure(Scale scale);

    /// <summary>
    /// <b>What falls due</b> in a period (SPEC 2.3): weekly needs, the amount for each nominated weekday in it;
    /// monthly needs, their weekly shares (<see cref="ScaleMaths.MonthShareInPeriod"/>) from each month it touches;
    /// bills, the amount for each occurrence in it not yet paid. Funded ahead and the runway use this, because
    /// for a bill they need the real amount in the real week.
    /// </summary>
    public abstract Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday);

    /// <summary>
    /// <b>What to set aside</b> in a week or fortnight of the viewed month, as shown at those scales (SPEC 2.3).
    /// Weekly and monthly needs show what falls due. A bill shows weekly shares of the viewed month's
    /// <see cref="NeededForMonth"/> figure, for the nominated weekdays in the period that fall in that month.
    /// </summary>
    /// <param name="period">The week or fortnight.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday that counts weeks.</param>
    /// <param name="viewedMonth">The month being viewed.</param>
    /// <param name="carryIn">The carry into the viewed month; for a bill, with its paid-through as at the month's start.</param>
    public virtual Money SetAsideInPeriod(DatePeriod period, DayOfWeek nominatedWeekday, YearMonth viewedMonth, Money carryIn) =>
        DueInPeriod(period, nominatedWeekday);

    /// <summary>
    /// The Now (actual) figure for the scale's period containing the reference date: at the Month scale
    /// <see cref="NeededForMonth"/>, at the Week and Fortnight scales <see cref="SetAsideInPeriod"/> for the
    /// reference date's month, and at the Year scale <see cref="DueInPeriod"/> over the year.
    /// </summary>
    /// <remarks>
    /// A bill uses its own paid-through date at every scale. Callers that keep two paid-through dates (the
    /// month's start for the month's own figure, today for what is to come) call the three methods directly.
    /// </remarks>
    public Money NowFigure(Scale scale, DateOnly reference, DayOfWeek nominatedWeekday, Money carryIn) => scale switch
    {
        Scale.Month => NeededForMonth(YearMonth.From(reference), nominatedWeekday, carryIn),
        Scale.Year => DueInPeriod(ScaleMaths.PeriodFor(scale, reference), nominatedWeekday),
        _ => SetAsideInPeriod(ScaleMaths.PeriodFor(scale, reference), nominatedWeekday, YearMonth.From(reference), carryIn),
    };

    /// <summary>How much more the month needs allocated: needed less allocated, never below zero.</summary>
    /// <remarks>The month's inputs are as for <see cref="NeededForMonth"/>.</remarks>
    public Money Underfunded(YearMonth month, DayOfWeek nominatedWeekday, Money carryIn, Money allocatedInMonth) =>
        Underfunded(NeededForMonth(month, nominatedWeekday, carryIn), allocatedInMonth);

    /// <summary>Needed less allocated in the month, never below zero.</summary>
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
        mode == NeedMode.TopUp ? (monthFigure - carryIn.ClampToZero()).ClampToZero() : monthFigure;
}

/// <summary>How a weekly or monthly need treats money carried in from last month (SPEC 2.2).</summary>
public enum NeedMode
{
    /// <summary>Top up to the month's figure: money left over from last month counts towards it. The default.</summary>
    TopUp = 0,

    /// <summary>Set aside the whole figure every month, whatever is carried in, so a balance builds over time.</summary>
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

    /// <inheritdoc />
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, Money carryIn) =>
        ApplyMode(Mode, PerWeek * Weekdays.CountInMonth(month, nominatedWeekday), carryIn);

    /// <inheritdoc />
    public override Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(PerWeek, new Fraction(52, 1), scale);

    /// <summary>The amount for each nominated weekday in the period.</summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday) =>
        PerWeek * Weekdays.CountInRange(period.Start, period.End, nominatedWeekday);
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
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, Money carryIn) =>
        ApplyMode(Mode, Amount, carryIn);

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
/// A bill: an amount due on a schedule. <see cref="PaidThrough"/> is the date of the latest occurrence a real
/// transaction has settled, supplied by the caller; the engine never guesses "paid" from dates or balances.
/// </summary>
public sealed record BillNeed : Need
{
    /// <summary>Creates the need.</summary>
    /// <param name="amount">The amount due each occurrence.</param>
    /// <param name="schedule">When it is due.</param>
    /// <param name="paidThrough">
    /// The latest occurrence date settled by a real transaction. It may be any date, not only an occurrence date:
    /// for a bill never paid the API passes the day before the bill starts, so earlier unpaid occurrences count as
    /// overdue. Null means nothing before the month in question is owed.
    /// </param>
    /// <exception cref="ArgumentException">The amount is negative or the schedule is missing.</exception>
    public BillNeed(Money amount, Schedule schedule, DateOnly? paidThrough)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        Amount = RequireNotNegative(amount, nameof(amount));
        Schedule = schedule;
        PaidThrough = paidThrough;
    }

    /// <summary>The amount due each occurrence.</summary>
    public Money Amount { get; }

    /// <summary>When it is due.</summary>
    public Schedule Schedule { get; }

    /// <summary>The date up to which occurrences are settled (any date, not only an occurrence date), or null.</summary>
    public DateOnly? PaidThrough { get; }

    /// <summary>
    /// The first unpaid occurrence as seen from the month: the first occurrence after <see cref="PaidThrough"/>,
    /// or with nothing paid, the first on or after the first of the month. Null if there is none.
    /// </summary>
    public DateOnly? NextUnpaid(YearMonth month) =>
        PaidThrough is { } paid ? Schedule.NextAfter(paid) : Schedule.NextOnOrAfter(month.First);

    /// <summary>
    /// If the next unpaid occurrence is in this month or earlier: the amount times the unpaid occurrences up to
    /// the end of the month, less carry-over. Otherwise the amount less carry-over, spread over the months up to
    /// and including the due month and rounded up to the cent. Never below zero.
    /// </summary>
    /// <remarks>
    /// SPEC 2.2: <paramref name="carryIn"/> (floored at zero) and <see cref="PaidThrough"/> must be as they stood
    /// when the month began, so a payment made during the month, early, late or on the day, never moves the figure.
    /// </remarks>
    public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, Money carryIn)
    {
        var carry = carryIn.ClampToZero();
        if (NextUnpaid(month) is not { } next) return Money.Zero;
        if (next <= month.Last)
        {
            int count = Schedule.Occurrences(next, month.Last).Count();
            return (Amount * count - carry).ClampToZero();
        }
        int months = YearMonth.From(next) - month + 1;
        return (Amount - carry).DivideCeiling(months).ClampToZero();
    }

    /// <inheritdoc />
    public override Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(Amount, Schedule.OccurrencesPerYear, scale);

    /// <summary>
    /// The amount times the unpaid occurrences dated before the given date, counting from the first occurrence
    /// after <see cref="PaidThrough"/>. Zero when nothing has been paid through (null).
    /// </summary>
    public override Money OverdueBefore(DateOnly date)
    {
        if (PaidThrough is not { } paid || date == DateOnly.MinValue) return Money.Zero;
        var end = date.AddDays(-1);
        if (paid >= end) return Money.Zero;
        return Amount * Schedule.Occurrences(paid.AddDays(1), end).Count();
    }

    /// <summary>
    /// Weekly shares of the viewed month's <see cref="NeededForMonth"/> figure, for the nominated weekdays in the
    /// period that fall in that month. So 400.00 fully due this month shows 100.00 a week in a four-week month.
    /// </summary>
    public override Money SetAsideInPeriod(DatePeriod period, DayOfWeek nominatedWeekday, YearMonth viewedMonth, Money carryIn) =>
        ScaleMaths.MonthShareInPeriod(NeededForMonth(viewedMonth, nominatedWeekday, carryIn), viewedMonth, period, nominatedWeekday);

    /// <summary>The amount times the occurrences in the period, not counting any on or before <see cref="PaidThrough"/>.</summary>
    public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday)
    {
        var start = period.Start;
        if (PaidThrough is { } paid && paid >= start)
        {
            if (paid >= period.End) return Money.Zero;
            start = paid.AddDays(1);
        }
        return Amount * Schedule.Occurrences(start, period.End).Count();
    }
}
