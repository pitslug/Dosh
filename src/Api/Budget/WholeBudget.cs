using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Engine;
using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Reports;
using Category = Budgeting.Api.Categories.Category;

namespace Budgeting.Api.Budget;

/// <summary>
/// One line of the whole budget's panel in its three columns, each cents and a whole number of dollars, or null where there is no
/// figure: the viewed month, the plan at the month, and the average of the last whole months.
/// </summary>
public sealed record WholeBudgetFigures(long? MonthCents, long? PlanCents, long? AverageCents);

/// <summary>The panel's levels: the three spending priorities, categories with no need, and savings.</summary>
public enum WholeBudgetLevel { Critical, Important, Flexible, NoNeed, Savings }

/// <summary>A category under a level; <c>CategoryId</c> is null for Hidden categories and for Uncategorised, which are not one category.</summary>
public sealed record WholeBudgetItem(Guid? CategoryId, string Name, long MonthCents, long PlanCents, long? AverageCents);

/// <summary>One level: its figures are its items' added up.</summary>
public sealed record WholeBudgetLevelView(WholeBudgetLevel Level, long MonthCents, long PlanCents, long? AverageCents, IReadOnlyList<WholeBudgetItem> Items);

/// <summary>
/// The whole budget (owner, 27 December 2026; docs/SPEC.md 4.46): what you make, spend by priority, save and have left.
/// <c>Spend</c> is the levels added up, <c>LeftOver</c> what you make less what you spend and save, as shown. <c>AverageMonths</c>
/// is how many whole months the averages cover, zero for none.
/// </summary>
public sealed record WholeBudgetView(
    WholeBudgetFigures Make,
    WholeBudgetFigures Spend,
    IReadOnlyList<WholeBudgetLevelView> Levels,
    WholeBudgetLevelView? Save,
    WholeBudgetFigures LeftOver,
    int AverageMonths,
    int OverspentCount,
    int ShortCount);

/// <summary>
/// Works out <see cref="WholeBudgetView"/> only from what the budget read already holds: its rows, its month answer (each category's
/// Plan and status) and its report lines. No query of its own. Called only from <see cref="BudgetService.MonthAsync"/>, like
/// <see cref="DaysOfCash"/>. Income and spending come only from <see cref="ReportLines"/>; what is saved is what was allocated to the
/// savings categories, whose own spending is in no figure, because it was counted when it was put away.
/// </summary>
public static class WholeBudget
{
    /// <summary>The most whole months the average looks back over.</summary>
    public const int AverageOver = 12;

    public const string HiddenName = "Hidden categories";
    public const string UncategorisedName = "Uncategorised";

    /// <summary>A category's exact figures before rounding; the average is the sum over the months, not yet divided.</summary>
    private sealed class Exact
    {
        public long Month;
        public long Plan;
        public long Past;
        public void Add(Exact other)
        {
            Month = checked(Month + other.Month);
            Plan = checked(Plan + other.Plan);
            Past = checked(Past + other.Past);
        }
    }

    private sealed record Row(Guid? CategoryId, string Name, Exact Figures);

    /// <param name="s">The read's snapshot.</param>
    /// <param name="view">The read's month answer, for each category's Plan and status and the pay's Plan.</param>
    /// <param name="lines">Every report line of the budget, on every account (<see cref="Reports.ReportLedger.EveryLine"/>).</param>
    public static WholeBudgetView For(BudgetSnapshot s, BudgetMonthView view, IReadOnlyList<ReportLine> lines)
    {
        try
        {
            return WorkOut(s, view, lines);
        }
        catch (OverflowException e) // Amounts that cannot be added up. Nothing here asks the engine to judge a row, so anything else is a bug.
        {
            throw BudgetComputation.CouldNotWorkOut(e);
        }
    }

    private static WholeBudgetView WorkOut(BudgetSnapshot s, BudgetMonthView view, IReadOnlyList<ReportLine> lines)
    {
        var month = YearMonth.Parse(view.Month);
        var (from, months) = AveragedMonths(s);
        bool InAverage(YearMonth m) => months > 0 && m >= from && m < s.CurrentMonth;

        // Every category that may be allocated to, with its exact figures, and Uncategorised under its own id.
        var leaves = BudgetOrder.Leaves(s).ToList();
        var figures = leaves.ToDictionary(l => l.Leaf.Id, _ => new Exact());
        figures[BudgetCalculator.UncategorisedId] = new Exact();
        foreach (var shown in view.Groups.SelectMany(g => g.Categories).SelectMany(c => c.Items.Count > 0 ? c.Items : [c])) figures[shown.Id].Plan = shown.Figures.PlanCents;

        var savings = leaves.Where(l => SavingsRule.IsSavings(l.Leaf.Priority)).Select(l => l.Leaf.Id).ToHashSet();
        long made = 0, madePast = 0;
        foreach (var line in lines)
        {
            var m = YearMonth.From(line.Date);
            var (now, past) = (m == month, InAverage(m));
            if (!now && !past) continue;
            if (line.Kind == ReportLineKind.Income)
            {
                if (now) made = checked(made + line.Amount.Cents);
                if (past) madePast = checked(madePast + line.Amount.Cents);
                continue;
            }
            var id = line.CategoryId!.Value;
            if (savings.Contains(id)) continue;
            var to = figures[id];
            if (now) to.Month = checked(to.Month + line.Amount.Cents);
            if (past) to.Past = checked(to.Past + line.Amount.Cents);
        }
        foreach (var a in s.Allocations.Where(a => savings.Contains(a.CategoryId)))
        {
            var m = YearMonth.FromKey(a.Month);
            var to = figures[a.CategoryId];
            if (m == month) to.Month = checked(to.Month + a.AmountCents);
            if (InAverage(m)) to.Past = checked(to.Past + a.AmountCents);
        }

        // Each level's rows as shown: the named categories by plan, then average, then name; Uncategorised; the hidden ones as one.
        WholeBudgetLevel LevelOf(Category c) => c.Priority switch
        {
            _ when SavingsRule.IsSavings(c.Priority) => WholeBudgetLevel.Savings,
            _ when s.Needs.GetValueOrDefault(c.Id) is null or BufferNeed => WholeBudgetLevel.NoNeed,
            CategoryPriority.Critical => WholeBudgetLevel.Critical,
            CategoryPriority.Important => WholeBudgetLevel.Important,
            _ => WholeBudgetLevel.Flexible,
        };
        var byLevel = leaves.ToLookup(l => LevelOf(l.Leaf));
        List<Row> RowsOf(WholeBudgetLevel level)
        {
            var rows = byLevel[level].Where(l => !l.Hidden).Select(l => new Row(l.Leaf.Id, l.Leaf.Name, figures[l.Leaf.Id]))
                .OrderByDescending(r => r.Figures.Plan).ThenByDescending(r => r.Figures.Past).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.CategoryId)
                .ToList();
            if (level == WholeBudgetLevel.NoNeed) rows.Add(new Row(null, UncategorisedName, figures[BudgetCalculator.UncategorisedId]));
            var hidden = new Exact();
            foreach (var l in byLevel[level].Where(l => l.Hidden)) hidden.Add(figures[l.Leaf.Id]);
            rows.Add(new Row(null, HiddenName, hidden));
            return rows;
        }

        var spending = new[] { WholeBudgetLevel.Critical, WholeBudgetLevel.Important, WholeBudgetLevel.Flexible, WholeBudgetLevel.NoNeed }
            .Select(level => (Level: level, Rows: RowsOf(level))).ToList();
        var (spend, levels) = Shared(spending, months);
        var (save, saved) = Shared([(WholeBudgetLevel.Savings, RowsOf(WholeBudgetLevel.Savings))], months);

        var make = new WholeBudgetFigures(WholeDollars.Round(made, 1),
            s.ActivePays.Any() ? WholeDollars.Round(view.PlanPayCents, 1) : null,
            months > 0 ? WholeDollars.Round(madePast, months) : null);
        long? Left(long? makes, long? spends, long? saves) => checked(makes - spends - saves);
        var shownStatuses = view.Groups.SelectMany(g => g.Categories).Where(c => !c.IsHidden)
            .SelectMany(c => c.Items.Count > 0 ? c.Items.Where(i => !i.IsHidden) : [c]).Select(c => c.Figures.Status).ToList();
        return new WholeBudgetView(
            make,
            spend,
            levels,
            saved.SingleOrDefault(),
            new WholeBudgetFigures(
                // This month's bills may still be to come, so what is left so far would read as money to spare.
                month < s.CurrentMonth ? Left(make.MonthCents, spend.MonthCents, save.MonthCents) : null,
                Left(make.PlanCents, spend.PlanCents, save.PlanCents),
                Left(make.AverageCents, spend.AverageCents, save.AverageCents)),
            months,
            shownStatuses.Count(x => x == BudgetStatus.Overspent),
            shownStatuses.Count(x => x == BudgetStatus.Short));
    }

    /// <summary>
    /// The levels' total rounded once and shared down to every row (<see cref="WholeDollars"/>). A row, then a level, with nothing in
    /// any column as shown is left out, which changes no sum.
    /// </summary>
    private static (WholeBudgetFigures Total, List<WholeBudgetLevelView> Levels) Shared(IReadOnlyList<(WholeBudgetLevel Level, List<Row> Rows)> levels, int months)
    {
        (long Total, long[] ByLevel, List<long[]> ByRow) Column(Func<Exact, long> of, int over)
        {
            var sums = levels.Select(l => l.Rows.Aggregate(0L, (sum, r) => checked(sum + of(r.Figures)))).ToList();
            var total = WholeDollars.Round(sums.Aggregate(0L, (sum, x) => checked(sum + x)), over);
            var byLevel = WholeDollars.Split(total, sums, over);
            return (total, byLevel, levels.Select((l, i) => WholeDollars.Split(byLevel[i], l.Rows.Select(r => of(r.Figures)).ToList(), over)).ToList());
        }
        var now = Column(f => f.Month, 1);
        var plan = Column(f => f.Plan, 1);
        // With no whole month nothing was added up, so the shares are zeros that are never shown.
        var past = Column(f => f.Past, Math.Max(1, months));
        long? Average(long cents) => months > 0 ? cents : null;

        var views = new List<WholeBudgetLevelView>();
        for (var l = 0; l < levels.Count; l++)
        {
            var items = levels[l].Rows
                .Select((r, i) => new WholeBudgetItem(r.CategoryId, r.Name, now.ByRow[l][i], plan.ByRow[l][i], Average(past.ByRow[l][i])))
                .Where(i => i.MonthCents != 0 || i.PlanCents != 0 || i.AverageCents is not (null or 0))
                .ToList();
            if (items.Count > 0) views.Add(new WholeBudgetLevelView(levels[l].Level, now.ByLevel[l], plan.ByLevel[l], Average(past.ByLevel[l]), items));
        }
        return (new WholeBudgetFigures(now.Total, plan.Total, Average(past.Total)), views);
    }

    /// <summary>
    /// The whole months the average covers: up to <see cref="AverageOver"/> before today's month, from the budget's first whole month
    /// (the month of its earliest transaction on a cash or card account when that is on the 1st, otherwise the next). None gives zero.
    /// </summary>
    private static (YearMonth From, int Months) AveragedMonths(BudgetSnapshot s)
    {
        var spendable = s.Accounts.Where(a => a.Group is AccountGroup.Cash or AccountGroup.Credit).Select(a => a.Id).ToHashSet();
        DateOnly? earliest = null;
        foreach (var t in s.Transactions)
            if (spendable.Contains(t.AccountId) && (earliest is null || t.Date < earliest)) earliest = t.Date;
        if (earliest is not { } began) return (s.CurrentMonth, 0);
        var first = began.Day == 1 ? YearMonth.From(began) : YearMonth.From(began).AddMonths(1);
        var furthest = s.CurrentMonth.AddMonths(-AverageOver);
        var from = first > furthest ? first : furthest;
        return from >= s.CurrentMonth ? (s.CurrentMonth, 0) : (from, s.CurrentMonth - from);
    }
}
