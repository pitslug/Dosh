using System.Globalization;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Budget;

/// <summary>
/// The runway of SPEC 4.6: periods from the current one forward (8 weeks, 6 fortnights, 6 months, or 12 months
/// for the year scale), pay per period, and per leaf category with a need the Now need in each period, whether a
/// bill falls in it, and whether the category's available balance covers its need up to the end of that period.
/// </summary>
public static class RunwayShaper
{
    public static RunwayView Shape(BudgetComputation c, Scale scale)
    {
        var s = c.Snapshot;
        // The current period holds today when the month viewed is this month, otherwise the month's first day.
        var reference = c.Month == s.CurrentMonth ? s.Today : c.Month.First;
        var periods = Periods(scale, reference);

        var runwayPeriods = periods.Select(p => new RunwayPeriod(p.Start, p.End, Label(scale, p), PayIn(s, p))).ToList();

        var rows = new List<RunwayRow>();
        foreach (var (leaf, hidden) in BudgetOrder.Leaves(s))
        {
            if (hidden || c.Needs.GetValueOrDefault(leaf.Id) is not { } need) continue;
            var available = c.Row(leaf.Id).Available;
            var bill = s.BillByCategory.GetValueOrDefault(leaf.Id);
            var cumulative = Money.Zero;
            var cells = new List<RunwayCell>();
            for (var i = 0; i < periods.Count; i++)
            {
                var p = periods[i];
                // Overdue bills come first: anything unpaid from before the runway starts is owed in its first period.
                var needed = need.NowForPeriod(p, c.Weekday) + (i == 0 ? need.OverdueBefore(p.Start) : Money.Zero);
                cumulative += needed;
                cells.Add(new RunwayCell(needed.Cents, cumulative <= available.ClampToZero(), bill is not null && FallsIn(bill, p)));
            }
            rows.Add(new RunwayRow(leaf.Id, leaf.Name, available.Cents, cells));
        }
        return new RunwayView(runwayPeriods, rows, c.OverallFundedAhead.CoveredThrough);
    }

    private static List<DatePeriod> Periods(Scale scale, DateOnly reference)
    {
        if (scale is Scale.Month or Scale.Year)
        {
            var first = YearMonth.From(reference);
            return Enumerable.Range(0, scale == Scale.Month ? 6 : 12)
                .Select(k => first.AddMonths(k)).Select(m => new DatePeriod(m.First, m.Last)).ToList();
        }
        var current = ScaleMaths.PeriodFor(scale, reference);
        var days = current.End.DayNumber - current.Start.DayNumber + 1;
        return Enumerable.Range(0, scale == Scale.Week ? 8 : 6)
            .Select(k => new DatePeriod(current.Start.AddDays(k * days), current.End.AddDays(k * days))).ToList();
    }

    private static string Label(Scale scale, DatePeriod p) => scale is Scale.Month or Scale.Year
        ? p.Start.ToString("MMM yyyy", CultureInfo.InvariantCulture)
        : p.Start.ToString("d MMM", CultureInfo.InvariantCulture);

    /// <summary>Every active pay's amount times its occurrences in the period, counting none before the pay starts.</summary>
    private static long PayIn(BudgetSnapshot s, DatePeriod period) => s.ActivePays.Sum(pay =>
    {
        var from = ScheduledRules.ClipToStart(pay, period.Start);
        if (from > period.End) return 0;
        return new Pay(Money.FromCents(pay.AmountCents), ScheduleMapping.ToEngine(pay)).NowForPeriod(new DatePeriod(from, period.End)).Cents;
    });

    private static bool FallsIn(ScheduledItem bill, DatePeriod period)
    {
        var from = ScheduledRules.ClipToStart(bill, period.Start);
        return from <= period.End && ScheduleMapping.ToEngine(bill).Occurrences(from, period.End).Any();
    }
}
