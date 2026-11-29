using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Needs;

/// <summary>An income stream: an amount received on a schedule.</summary>
public sealed record Pay
{
    /// <summary>Creates the pay.</summary>
    /// <exception cref="ArgumentException">The amount is negative or the schedule is missing.</exception>
    public Pay(Money amount, Schedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (amount.IsNegative) throw new ArgumentOutOfRangeException(nameof(amount), amount, "Pay cannot be negative.");
        Amount = amount;
        Schedule = schedule;
    }

    /// <summary>The amount each time.</summary>
    public Money Amount { get; }

    /// <summary>When it arrives.</summary>
    public Schedule Schedule { get; }

    /// <summary>The Plan (averaged) figure: amount times occurrences per year, divided by 52, 26, 12 or 1.</summary>
    public Money PlanFigure(Scale scale) => ScaleMaths.PlanFigure(Amount, Schedule.OccurrencesPerYear, scale);

    /// <summary>The Now (actual) figure: the amount times the occurrences in the scale's period containing the reference date.</summary>
    public Money NowFigure(Scale scale, DateOnly reference) => NowForPeriod(ScaleMaths.PeriodFor(scale, reference));

    /// <summary>The amount times the occurrences in the period.</summary>
    public Money NowForPeriod(DatePeriod period) => Amount * Schedule.Occurrences(period.Start, period.End).Count();
}
