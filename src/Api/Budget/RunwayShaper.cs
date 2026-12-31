using System.Globalization;
using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Budget;

/// <summary>
/// The runway of SPEC 4.6: periods from the current one forward (8 weeks, 6 fortnights, 6 months, or 12 months
/// for the year scale), pay per period (each pay named, an estimate only), and per visible leaf category with a need
/// what falls due in each period from today, whether a need by a date falls in it, and whether the category's covering
/// money (today's month) or positive Available (any other month) covers what falls due up to the end of that period.
/// A category with line items that have rows gets a row of their sums just before them.
/// </summary>
public static class RunwayShaper
{
    public static RunwayView Shape(BudgetComputation c, Scale scale)
    {
        var s = c.Snapshot;
        // The current period holds today when the month viewed is this month, otherwise the month's first day.
        var reference = c.Month == s.CurrentMonth ? s.Today : c.Month.First;
        var periods = Periods(scale, reference);

        var runwayPeriods = periods.Select(p =>
        {
            var pays = PaysIn(s, p);
            return new RunwayPeriod(p.Start, p.End, Label(scale, p), pays.Sum(x => x.AmountCents), pays);
        }).ToList();

        RunwayRow? LeafRow(Category leaf)
        {
            // The monthly buffer falls due on nothing, so it has no row, as before it was nominated; nor does a goal (docs/SPEC.md 4.46).
            if (c.Needs.GetValueOrDefault(leaf.Id) is not { } need || need is BufferNeed || s.IsGoal(leaf.Id)) return null;
            var available = c.Row(leaf.Id).Available;
            // Covering money in today's month, so a need paid early stays covered; the month's Available otherwise (SPEC 4.9).
            var money = c.Month == s.CurrentMonth ? c.Covering(leaf.Id) : available.ClampToZero();
            var bill = need is BillNeed ? s.BillByCategory.GetValueOrDefault(leaf.Id) : null;
            var cumulative = Money.Zero;
            var cells = new List<RunwayCell>();
            foreach (var p in periods)
            {
                var needed = need.DueInPeriod(p, c.Weekday);
                cumulative += needed;
                cells.Add(new RunwayCell(needed.Cents, cumulative <= money, bill is not null && StillToCome(s, bill, p).Any()));
            }
            return new RunwayRow(leaf.Id, leaf.Name, available.Cents, cells, false);
        }

        // Display order; hidden categories, and line items under a hidden category, have no row.
        var rows = new List<RunwayRow>();
        foreach (var top in BudgetOrder.Groups(s).SelectMany(g => BudgetOrder.TopLevel(s, g.Id)).Where(t => !t.IsHidden))
        {
            if (s.IsLeaf(top.Id))
            {
                if (LeafRow(top) is { } row) rows.Add(row);
                continue;
            }
            var itemRows = BudgetOrder.Items(s, top.Id).Where(i => !i.IsHidden).Select(LeafRow).OfType<RunwayRow>().ToList();
            if (itemRows.Count == 0) continue;
            var parentAvailable = BudgetOrder.Items(s, top.Id).Sum(i => c.Row(i.Id).Available.Cents);
            rows.Add(new RunwayRow(top.Id, top.Name, parentAvailable, ParentCells(itemRows, periods.Count), true));
            rows.AddRange(itemRows);
        }
        return new RunwayView(runwayPeriods, rows, c.OverallFundedAhead.CoveredThrough);
    }

    /// <summary>
    /// A parent's cells from its line items' rows: what is needed added up, a bill if any line item has one, and funded
    /// only when every line item is funded. A cell's funded means covered through the end of its period, for a leaf and
    /// a parent alike, so a line item that fell short earlier keeps the parent unfunded even where nothing is needed.
    /// </summary>
    private static List<RunwayCell> ParentCells(IReadOnlyList<RunwayRow> items, int count) =>
        Enumerable.Range(0, count).Select(i =>
        {
            var cells = items.Select(r => r.Cells[i]).ToList();
            return new RunwayCell(cells.Sum(x => x.NeededCents), cells.All(x => x.Funded), cells.Any(x => x.HasBill));
        }).ToList();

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

    /// <summary>
    /// Each active pay landing in the period, with its amount times its occurrences there on or after today and its start
    /// date (an estimate; no deposit is ever matched), ordered by its first date in the period, then name, then id.
    /// </summary>
    private static List<RunwayPay> PaysIn(BudgetSnapshot s, DatePeriod period)
    {
        var landing = new List<(DateOnly First, RunwayPay Pay)>();
        foreach (var pay in s.ActivePays)
        {
            var dates = StillToCome(s, pay, period).ToList();
            if (dates.Count == 0) continue;
            landing.Add((dates[0], new RunwayPay(pay.Id, pay.Name, (Money.FromCents(pay.AmountCents) * dates.Count).Cents)));
        }
        return landing.OrderBy(x => x.First).ThenBy(x => x.Pay.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Pay.ScheduledItemId)
            .Select(x => x.Pay).ToList();
    }

    /// <summary>The item's occurrences in the period on or after today and its start date.</summary>
    private static IEnumerable<DateOnly> StillToCome(BudgetSnapshot s, ScheduledItem item, DatePeriod period) =>
        ScheduledRules.StillToCome(item, period.Start > s.Today ? period.Start : s.Today, period.End);
}
