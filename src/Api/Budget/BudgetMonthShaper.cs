using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Category = Budgeting.Api.Categories.Category;
using CategoryKind = Budgeting.Api.Categories.CategoryKind;

namespace Budgeting.Api.Budget;

/// <summary>Shapes one engine run into the budget month response of SPEC 4.6.</summary>
public static class BudgetMonthShaper
{
    public static BudgetMonthView Shape(BudgetComputation c, Scale scale, BudgetMode mode)
    {
        var s = c.Snapshot;
        var month = c.Month;
        // The read is at the month or the week (BudgetQuery.ReadScale). The week's Now figure is for the week holding today
        // when today is in the month being viewed, otherwise the week holding the month's first day (BudgetComputation.Reference).
        var leafFigures = c.Leaves.ToDictionary(id => id, id => LeafFigures(c, id, scale));

        // A group's heading and a category's row add up only what is shown in them (owner, 4 December 2026): a hidden
        // category or line item has no row on the budget page, so it is left out of the figures above it. A hidden category
        // holding line items hides them all, so its own row (its entry in the page's Hidden list) adds up every one.
        FiguresView Combined(Guid id, IReadOnlyList<Guid> leafIds)
        {
            var money = CategoryRollup.Rollup(leafIds.Select(c.Row), leafIds.ToDictionary(l => l, _ => id)).GetValueOrDefault(id) ?? CategoryMonth.Empty(id);
            var parts = leafIds.Select(l => leafFigures[l]).ToList();
            var weeks = parts.Where(p => p.FundedWeeks is not null).Select(p => p.FundedWeeks).Min();
            return new FiguresView(
                parts.Sum(p => p.NeededCents), parts.Sum(p => p.MonthNeededCents), parts.Sum(p => p.PlanCents),
                money.Allocated.Cents, money.Activity.Cents, money.Available.Cents, parts.Sum(p => p.UnderfundedCents),
                money.CashOverspent.Cents, money.CreditOverspent.Cents, weeks,
                parts.Count == 0 ? BudgetStatus.Covered : parts.Max(p => p.Status));
        }

        BudgetCategoryView Node(Category cat)
        {
            var items = BudgetOrder.Items(s, cat.Id).Select(Node).ToList();
            if (items.Count > 0)
            {
                var leafIds = BudgetOrder.Items(s, cat.Id).Where(i => cat.IsHidden || !i.IsHidden).Select(i => i.Id).ToList();
                return new BudgetCategoryView(cat.Id, cat.Name, cat.Kind, cat.IsHidden, cat.Priority, null, null, Combined(cat.Id, leafIds), null, items);
            }
            var (need, bill) = NeedDetails(c, cat.Id);
            return new BudgetCategoryView(cat.Id, cat.Name, cat.Kind, cat.IsHidden, cat.Priority, need, bill, leafFigures[cat.Id], Funding(c, cat.Id, cat.Kind, leafFigures[cat.Id], scale), []);
        }

        var groups = BudgetOrder.Groups(s).Select(g =>
        {
            var top = BudgetOrder.TopLevel(s, g.Id).ToList();
            var leafIds = top.Where(t => !t.IsHidden)
                .SelectMany(t => s.IsLeaf(t.Id) ? [t.Id] : BudgetOrder.Items(s, t.Id).Where(i => !i.IsHidden).Select(i => i.Id)).ToList();
            var (returnCents, laterCents, hasLater) = GroupHide.Figures(c, g.Id);
            return new BudgetGroupView(g.Id, g.Name, Combined(g.Id, leafIds), top.Select(Node).ToList())
            {
                SystemKind = g.SystemKind,
                ReturnOnHideCents = returnCents,
                LaterAllocatedCents = laterCents,
                HasLaterAllocations = hasLater,
            };
        }).ToList();

        var pays = s.ActivePays
            .Select(p => new PayView(p.Id, p.Name, p.AmountCents, ScheduledRules.NextDue(p, s.Today)))
            .OrderBy(p => p.NextDate ?? DateOnly.MaxValue).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.ScheduledItemId)
            .ToList();
        var planPay = s.ActivePays.Aggregate(Money.Zero, (sum, p) =>
            ScheduleMapping.TryToEngine(p) is { } schedule ? sum + new Pay(Money.FromCents(p.AmountCents), schedule).PlanFigure(scale) : sum);

        var r = c.MonthResult;
        return new BudgetMonthView(
            month.ToString(),
            scale,
            mode,
            r.Unallocated.Cents,
            r.Income.Cents,
            r.FutureDraw.Cents,
            r.CashOverspent.Cents,
            c.Row(BudgetCalculator.UncategorisedId).Available.Cents,
            planPay.Cents,
            leafFigures.Values.Sum(f => f.PlanCents),
            // With no needs there is nothing to cover, so no figure rather than the engine's 104-week cap.
            c.FundedWeeks.Count == 0 ? null : new FundedAheadView(c.OverallFundedAhead.Weeks, c.OverallFundedAhead.CoveredThrough),
            Weekdays.CountInMonth(month, s.Weekday),
            s.Weekday,
            WeeksToPay(pays, s.Today, s.Weekday),
            pays,
            ComingUp(c),
            groups)
        {
            Buffer = Buffer(c),
            Fund = Fund(c, leafFigures),
            DaysOfCash = Reports.DaysOfCash.For(s),
        };
    }

    /// <summary>
    /// The headline's Fund figures: every visible leaf funded in full, and what the default purse would add; and the same for
    /// Fund until next pay, offered only in today's month with a pay set up (SPEC 4.9).
    /// </summary>
    private static FundView Fund(BudgetComputation c, IReadOnlyDictionary<Guid, FiguresView> leafFigures)
    {
        var targets = UnderfundedFunding.Targets(c.Snapshot, c.Month, leafFigures.ToDictionary(f => f.Key, f => f.Value.UnderfundedCents), only: null);
        FundUntilPayView? untilPay = null;
        if (c.UntilPay is { } period)
        {
            var untilTargets = UnderfundedFunding.UntilPayTargets(c);
            untilPay = new FundUntilPayView(period.PayName, period.PayDate, period.Through,
                UnderfundedFunding.Plan(untilTargets, purseCents: null).TotalCents,
                UnderfundedFunding.Plan(untilTargets, UnderfundedFunding.FromUnallocatedUntilPay(c)).TotalCents);
        }
        return new FundView(
            UnderfundedFunding.Plan(targets, purseCents: null).TotalCents,
            UnderfundedFunding.Plan(targets, UnderfundedFunding.FromUnallocated(c)).TotalCents)
        {
            UntilPay = untilPay,
        };
    }

    /// <summary>The monthly buffer for the viewed month (docs/SPEC.md 4.9), every figure from the engine.</summary>
    private static BufferView? Buffer(BudgetComputation c)
    {
        var s = c.Snapshot;
        if (s.Buffer is not { } state) return null;
        if (!state.InEffect || c.Needs.GetValueOrDefault(state.Category.Id) is not BufferNeed need)
            return new BufferView(state.Category.Id, false, state.NotInEffect, null, [], null, null, null, [], null, null);

        var id = state.Category.Id;
        var row = c.Row(id);
        var parts = s.BufferCounted
            .Select(x => (x.CategoryId, Part: MonthlyBuffer.PartFor(x.Need, c.Month, c.Weekday)!.Value))
            .Select(x => new BufferPartView(x.CategoryId, x.Part.Plan.Cents, x.Part.Base.Cents, x.Part.Difference.Cents))
            .ToList();
        // Capped by the lowest Available from the viewed month on, so a release never overdraws a later month.
        var lowest = c.LowestAvailableFromMonth(id);
        var release = need.Release(c.Month, c.Weekday, row.Allocated, lowest);
        var outlook = need.Outlook(c.Month, c.Weekday, row.Allocated, row.Available, lowestAvailable: lowest);
        return new BufferView(
            id, true, null,
            need.BufferFor(c.Month, c.Weekday).Cents,
            parts,
            release.Release.Cents,
            release.SetTo.Cents,
            row.Available.Cents,
            outlook.Months.Select(m => new BufferOutlookView(m.Month.ToString(), m.Change.Cents, m.HoldsAfter.Cents, m.IsLong)).ToList(),
            outlook.Lowest.Cents,
            outlook.LowestMonth.ToString());
    }

    /// <summary>
    /// Every occurrence of an active pay, and of an active need by a date in a visible category, from today to
    /// <see cref="BudgetComputation.ComingUpDays"/> days ahead, judged by date only (SPEC 4.9): nothing before today or
    /// before an item's start date, nothing overdue. A need is named after its category and is covered while its covering
    /// money plus the strip's extra reaches each date in turn. About today, whatever month is viewed.
    /// </summary>
    private static List<ComingUpView> ComingUp(BudgetComputation c)
    {
        var s = c.Snapshot;
        var hidden = BudgetOrder.Leaves(s).Where(l => l.Hidden).Select(l => l.Leaf.Id).ToHashSet();
        var categoryNames = s.Categories.ToDictionary(cat => cat.Id, cat => cat.Name);
        var end = s.Today.AddDays(BudgetComputation.ComingUpDays);
        var list = new List<ComingUpView>();
        foreach (var item in s.ScheduledItems.Where(i => i.IsActive))
        {
            var isBill = item.Kind == ScheduledKind.Bill;
            if (isBill && item.CategoryId is { } hiddenId && hidden.Contains(hiddenId)) continue;
            var dates = ScheduledRules.StillToCome(item, s.Today, end).ToList();
            if (dates.Count == 0) continue;
            if (!isBill)
            {
                list.AddRange(dates.Select(d => new ComingUpView(item.Kind, item.Id, null, item.Name, d, item.AmountCents, null)));
                continue;
            }
            // A need by a date is its category's need, so the strip names the category; only the kept one is listed.
            var categoryId = item.CategoryId!.Value;
            if (s.BillByCategory.GetValueOrDefault(categoryId)?.Id != item.Id) continue;
            var name = categoryNames.TryGetValue(categoryId, out var categoryName) ? categoryName : item.Name;
            var need = s.BillByCategory.GetValueOrDefault(categoryId)?.Id == item.Id ? c.Needs.GetValueOrDefault(categoryId) as BillNeed : null;
            var due = Money.Zero;
            foreach (var date in dates)
            {
                // Each date is judged on its own money: what was assigned towards it by its month (SPEC 2.2).
                due += Money.FromCents(item.AmountCents);
                var money = need is null ? Money.Zero : c.StripCovering(categoryId, need, date);
                list.Add(new ComingUpView(item.Kind, item.Id, categoryId, name, date, -item.AmountCents, due <= money));
            }
        }
        // A pay before a bill on the same day and name; the item id makes the order the same on every database.
        return list.OrderBy(e => e.Date).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Kind == ScheduledKind.Pay ? 0 : 1).ThenBy(e => e.ScheduledItemId).ToList();
    }

    private static FiguresView LeafFigures(BudgetComputation c, Guid id, Scale scale)
    {
        var row = c.Row(id);
        long needed = 0, monthNeeded = 0, plan = 0, underfunded = 0;
        if (c.Needs.GetValueOrDefault(id) is { } need)
        {
            // The month's own figure: the need as set up and figures from before the month (SPEC 2.2).
            var month = need.NeededForMonth(c.Month, c.Weekday, c.History(id));
            monthNeeded = month.Cents;
            needed = (scale switch
            {
                Scale.Month => month,
                // What "Fund this week" adds, so the figure reads zero once it is pressed (SPEC 2.3). The read takes no
                // other scale (BudgetQuery.ReadScale).
                Scale.Week => c.PeriodParts(id, scale).Aggregate(Money.Zero, (sum, p) => sum + p.Add),
                _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "The budget read is at the month or the week."),
            }).Cents;
            // A one-off's Plan is its cycle's share in the month (SPEC 2.3); every other need's is the same in every month.
            plan = need.PlanFigure(scale, c.Month).Cents;
            // Against the need's allocation target, so money carried in beyond the need counts and a released buffer is
            // never underfunded (docs/SPEC.md 2.2, "Underfunded").
            underfunded = need.Underfunded(c.Month, c.Weekday, c.History(id), row.Allocated).Cents;
        }
        var status = row.Available.IsNegative ? BudgetStatus.Overspent
            : underfunded > 0 ? BudgetStatus.Short
            : BudgetStatus.Covered;
        return new FiguresView(
            needed, monthNeeded, plan, row.Allocated.Cents, row.Activity.Cents, row.Available.Cents, underfunded,
            row.CashOverspent.Cents, row.CreditOverspent.Cents,
            c.FundedWeeks.TryGetValue(id, out var weeks) ? weeks : null, status);
    }

    /// <summary>The allocation each quick funding option would set, from this month's figures and the months before it.</summary>
    private static FundingView Funding(BudgetComputation c, Guid id, CategoryKind kind, FiguresView f, Scale scale)
    {
        var period = c.PeriodParts(id, scale).Select(p => new PeriodPartView(p.Month.ToString(), p.Add.Cents)).ToList();
        var plan = c.PeriodParts(id, scale, FundTarget.Plan).Select(p => new PeriodPartView(p.Month.ToString(), p.Add.Cents)).ToList();
        var earlier = c.EarlierMonths.Select(rows => rows.GetValueOrDefault(id) ?? CategoryMonth.Empty(id)).ToList();
        static Money Spent(CategoryMonth row) => (-row.Activity).ClampToZero();
        long? Average(Func<CategoryMonth, Money> figure) => earlier.Count == 0
            ? null
            : earlier.Aggregate(Money.Zero, (sum, row) => sum + figure(row)).DivideRounded(earlier.Count).Cents;
        var hasNeed = c.Needs.ContainsKey(id);
        var overfunded = hasNeed ? Math.Max(0, f.AllocatedCents - f.MonthNeededCents) : 0;
        // Take back what is left: never below zero, so money carried in from earlier months stays unless the owner types
        // a lower figure.
        var takeBack = Math.Min(Math.Max(0, f.AvailableCents), Math.Max(0, f.AllocatedCents));
        return new FundingView(
            f.AllocatedCents + f.UnderfundedCents,
            overfunded,
            earlier.Count == 0 ? null : earlier[0].Allocated.Cents,
            // A payment category's money leaves it by paying the card or loan, which is not spending: no Spent last month.
            earlier.Count == 0 || kind != CategoryKind.Normal ? null : Spent(earlier[0]).Cents,
            Average(row => row.Allocated),
            // Nor an average of it (review of 3 December 2026).
            kind != CategoryKind.Normal ? null : Average(Spent),
            earlier.Count,
            // Fund shortfall: the larger of what the need still asks and the overspend, so both are met. On a card
            // overspend Available is negative too (SPEC 2.4); covering it moves the whole card spend to the payment category.
            f.AllocatedCents + Math.Max(f.UnderfundedCents, Math.Max(0, -f.AvailableCents)),
            // Fund this week, fortnight or month: what it adds, possibly to two months (SPEC 2.3).
            period.Sum(p => p.AddCents),
            period,
            // Fund to Plan, following the view the same way.
            plan.Sum(p => p.AddCents),
            plan,
            // What fund underfunded may take from it for others (SPEC 2.2, "Spare").
            c.Spare(id).Cents,
            // The Plan month figure for funding (owner, 3 December 2026): what Fund to Plan funds to for a weekly, fortnightly or
            // monthly need; the Plan box shows it as a button for a weekly or fortnightly need. For a need by a date Fund to Plan
            // is Fund to Needed, so this is only its Plan.
            c.Needs.GetValueOrDefault(id) is { } need ? PeriodFunding.PlanMonthForFunding(need, c.Month).Cents : 0,
            // What is allocated to it in the months after the one viewed, added up: what Hide also returns (SPEC 4.9).
            c.LaterAllocated(id).Cents,
            // Whether any later month holds an allocation, judged per row (a sum of zero still counts).
            c.HasLaterAllocations(id))
        {
            // Trim back to this month's Needed; with no need there is nothing to trim back to.
            TrimToCents = hasNeed ? f.AllocatedCents - overfunded : null,
            TakeBackCents = takeBack,
            TakeBackToCents = f.AllocatedCents - takeBack,
        };
    }

    private static (NeedView? Need, BillView? Bill) NeedDetails(BudgetComputation c, Guid categoryId)
    {
        var s = c.Snapshot;
        var row = s.NeedRows.FirstOrDefault(n => n.CategoryId == categoryId);
        if (row is not null)
        {
            var figure = c.Needs.GetValueOrDefault(categoryId) switch
            {
                WeeklyNeed weekly => weekly.MonthFigure(c.Month, c.Weekday),
                FortnightlyNeed fortnightly => fortnightly.MonthFigure(c.Month, c.Weekday),
                MonthlyNeed monthly => monthly.Amount,
                _ => (Money?)null,
            };
            return (NeedView.From(row) with { MonthFigureCents = figure?.Cents }, null);
        }
        // The monthly buffer's need is synthesised, never stored: kind buffer, the month's Needed, no mode.
        if (c.Needs.GetValueOrDefault(categoryId) is BufferNeed buffer)
            return (new NeedView(NeedKind.Buffer, buffer.NeededForMonth(c.Month, c.Weekday, c.History(categoryId)).Cents, null, null), null);
        if (!s.BillByCategory.TryGetValue(categoryId, out var item) || c.Needs.GetValueOrDefault(categoryId) is not BillNeed need)
            return (null, null);

        var needView = NeedView.ForBill(item.AmountCents, item.Mode, item.Id);
        if (need.CycleFor(c.Month, c.History(categoryId)) is not { } cycle)
            return (needView, new BillView(item.Id, item.AmountCents, need.NextDue(), null, null, null, null, null));
        // In today's month "Due" is the first of the cycle's dates still to come, or the cycle's first date once all have passed.
        var dueDate = c.Month == s.CurrentMonth
            ? ScheduledRules.StillToCome(item, s.Today > cycle.Due ? s.Today : cycle.Due, cycle.End.Last).Cast<DateOnly?>().FirstOrDefault() ?? cycle.Due
            : cycle.Due;
        return (needView, new BillView(item.Id, item.AmountCents, need.NextDue(), dueDate, cycle.DueCount, cycle.Target.Cents, cycle.Assigned.Cents, cycle.MonthsLeft));
    }

    /// <summary>The next pay on or after today among the largest pays (ties: earliest), and the nominated weekdays until the day before it.</summary>
    private static WeeksToPayView? WeeksToPay(IReadOnlyList<PayView> pays, DateOnly today, DayOfWeek weekday)
    {
        var next = pays.Where(p => p.NextDate is not null)
            .OrderByDescending(p => p.AmountCents).ThenBy(p => p.NextDate)
            .FirstOrDefault();
        if (next?.NextDate is not { } date) return null;
        var weeks = date > today ? Weekdays.CountInRange(today, date.AddDays(-1), weekday) : 0;
        return new WeeksToPayView(next.Name, date, weeks);
    }
}

/// <summary>The budget's display order: groups, then their categories, then line items, each by sort order then name.</summary>
public static class BudgetOrder
{
    public static IEnumerable<CategoryGroup> Groups(BudgetSnapshot s) =>
        s.Groups.OrderBy(g => g.SortOrder).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id);

    public static IEnumerable<Category> TopLevel(BudgetSnapshot s, Guid groupId) =>
        Ordered(s.Categories.Where(c => c.GroupId == groupId && c.ParentId is null));

    public static IEnumerable<Category> Items(BudgetSnapshot s, Guid parentId) => Ordered(s.Children[parentId]);

    /// <summary>Every category and line item in display order, each category followed by its line items.</summary>
    public static IEnumerable<Category> All(BudgetSnapshot s) =>
        Groups(s).SelectMany(g => TopLevel(s, g.Id)).SelectMany(top => Items(s, top.Id).Prepend(top));

    /// <summary>Leaf categories in display order, each with whether it is hidden itself or under a hidden category.</summary>
    public static IEnumerable<(Category Leaf, bool Hidden)> Leaves(BudgetSnapshot s) =>
        Groups(s).SelectMany(g => TopLevel(s, g.Id)).SelectMany(top => s.IsLeaf(top.Id)
            ? [(top, top.IsHidden)]
            : Items(s, top.Id).Select(i => (i, top.IsHidden || i.IsHidden)));

    private static IEnumerable<Category> Ordered(IEnumerable<Category> categories) =>
        categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id);
}
