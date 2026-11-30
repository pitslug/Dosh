using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using EngineNeed = Budgeting.Engine.Needs.Need;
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
        // The Now figure at the week, fortnight or year scale is for the period holding today when today is in the
        // month being viewed, otherwise the period holding the month's first day.
        var reference = month.Contains(s.Today) ? s.Today : month.First;

        var leafFigures = c.Leaves.ToDictionary(id => id, id => LeafFigures(c, id, scale, reference));
        var parentOf = s.Categories.ToDictionary(cat => cat.Id, cat => cat.ParentId ?? cat.GroupId);
        var rolled = CategoryRollup.Rollup(c.Leaves.Select(c.Row), parentOf);

        FiguresView Combined(Guid id, IReadOnlyList<Guid> leafIds)
        {
            var money = rolled.GetValueOrDefault(id) ?? CategoryMonth.Empty(id);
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
                var leafIds = BudgetOrder.Items(s, cat.Id).Select(i => i.Id).ToList();
                return new BudgetCategoryView(cat.Id, cat.Name, cat.Kind, cat.IsHidden, cat.Priority, null, null, null, Combined(cat.Id, leafIds), null, items);
            }
            var (need, dueDate, bill) = NeedDetails(c, cat.Id);
            return new BudgetCategoryView(cat.Id, cat.Name, cat.Kind, cat.IsHidden, cat.Priority, need, dueDate, bill, leafFigures[cat.Id], Funding(c, cat.Id, leafFigures[cat.Id]), []);
        }

        var groups = BudgetOrder.Groups(s).Select(g =>
        {
            var top = BudgetOrder.TopLevel(s, g.Id).ToList();
            var leafIds = top.SelectMany(t => s.IsLeaf(t.Id) ? [t.Id] : BudgetOrder.Items(s, t.Id).Select(i => i.Id)).ToList();
            return new BudgetGroupView(g.Id, g.Name, Combined(g.Id, leafIds), top.Select(Node).ToList());
        }).ToList();

        var pays = s.ActivePays
            .Select(p => new PayView(p.Id, p.Name, p.AmountCents, ScheduledRules.NextDue(p, s.Settlements, s.Today)))
            .OrderBy(p => p.NextDate ?? DateOnly.MaxValue).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var planPay = s.ActivePays.Aggregate(Money.Zero, (sum, p) => sum + new Pay(Money.FromCents(p.AmountCents), ScheduleMapping.ToEngine(p)).PlanFigure(scale));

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
            ComingUp(s),
            groups);
    }

    /// <summary>How many days after today the coming-up list reaches; that last day is included.</summary>
    public const int ComingUpDays = 21;

    /// <summary>
    /// Every occurrence of an active pay, and every unpaid occurrence of an active bill in a visible category, from today
    /// to <see cref="ComingUpDays"/> days ahead, by date then name. A bill's unpaid occurrences before today are one
    /// entry dated at the earliest of them, with their total and count, so it comes first. Nothing before an item's
    /// start date is listed. A bill is named after its category. About today, whatever month is viewed.
    /// </summary>
    private static List<ComingUpView> ComingUp(BudgetSnapshot s)
    {
        var hidden = BudgetOrder.Leaves(s).Where(l => l.Hidden).Select(l => l.Leaf.Id).ToHashSet();
        var categoryNames = s.Categories.ToDictionary(c => c.Id, c => c.Name);
        var end = s.Today.AddDays(ComingUpDays);
        var list = new List<ComingUpView>();
        foreach (var item in s.ScheduledItems.Where(i => i.IsActive))
        {
            var bill = item.Kind == ScheduledKind.Bill;
            if (bill && item.CategoryId is { } categoryId && hidden.Contains(categoryId)) continue;
            // What is still to come, so the paid-through date as it stands now (SPEC 2.2).
            var paidThrough = s.Settlements.PaidThroughNow(item);
            // A bill counts from its first unpaid occurrence (overdue ones included); a pay from today. Paid-through
            // is never before the day before the start, so neither reaches before the start date.
            var from = bill ? paidThrough.AddDays(1) : ScheduledRules.ClipToStart(item, s.Today);
            if (from > end) continue;
            var amount = bill ? -item.AmountCents : item.AmountCents;
            // A bill is its category's need, so the strip names the category.
            var name = bill && item.CategoryId is { } cat && categoryNames.TryGetValue(cat, out var categoryName) ? categoryName : item.Name;
            var categoryOf = bill ? item.CategoryId : null;
            var dates = ScheduleMapping.ToEngine(item).Occurrences(from, end)
                .Where(d => d > paidThrough && !s.Settlements.IsLinked(item.Id, d))
                .ToList();
            // Overdue occurrences (only a bill's can be) are one entry, so a long-unpaid bill cannot flood the strip.
            var overdue = dates.Where(d => d < s.Today).ToList();
            if (overdue.Count > 0)
                list.Add(new ComingUpView(item.Kind, item.Id, categoryOf, name, overdue[0], amount * overdue.Count, overdue.Count));
            list.AddRange(dates.Where(d => d >= s.Today).Select(d => new ComingUpView(item.Kind, item.Id, categoryOf, name, d, amount, 0)));
        }
        // A pay before a bill on the same day and name; the item id makes the order the same on every database.
        return list.OrderBy(e => e.Date).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Kind == ScheduledKind.Pay ? 0 : 1).ThenBy(e => e.ScheduledItemId).ToList();
    }

    private static FiguresView LeafFigures(BudgetComputation c, Guid id, Scale scale, DateOnly reference)
    {
        var row = c.Row(id);
        long needed = 0, monthNeeded = 0, plan = 0, underfunded = 0;
        if (c.Needs.GetValueOrDefault(id) is { } need && c.MonthFigureNeeds.GetValueOrDefault(id) is { } monthNeed)
        {
            // The month's own figure: carry and paid-through as they stood when the month began.
            var month = monthNeed.NeededForMonth(c.Month, c.Weekday, row.Carry);
            monthNeeded = month.Cents;
            var period = ScaleMaths.PeriodFor(scale, reference);
            needed = (scale switch
            {
                Scale.Month => month,
                // Week and fortnight spread the viewed month's own figure across its weeks (SPEC 2.3), so a bill
                // uses the start-of-month inputs.
                Scale.Week or Scale.Fortnight => monthNeed.SetAsideInPeriod(period, c.Weekday, c.Month, row.Carry),
                // The year is what still falls due, so a bill uses the current paid-through.
                _ => need.DueInPeriod(period, c.Weekday),
            }).Cents;
            plan = need.PlanFigure(scale).Cents;
            underfunded = EngineNeed.Underfunded(month, row.Allocated).Cents;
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
    private static FundingView Funding(BudgetComputation c, Guid id, FiguresView f)
    {
        var earlier = c.EarlierMonths.Select(rows => rows.GetValueOrDefault(id) ?? CategoryMonth.Empty(id)).ToList();
        static Money Spent(CategoryMonth row) => (-row.Activity).ClampToZero();
        long? Average(Func<CategoryMonth, Money> figure) => earlier.Count == 0
            ? null
            : earlier.Aggregate(Money.Zero, (sum, row) => sum + figure(row)).DivideRounded(earlier.Count).Cents;
        return new FundingView(
            f.AllocatedCents + f.UnderfundedCents,
            c.MonthFigureNeeds.ContainsKey(id) ? Math.Max(0, f.AllocatedCents - f.MonthNeededCents) : 0,
            earlier.Count == 0 ? null : earlier[0].Allocated.Cents,
            earlier.Count == 0 ? null : Spent(earlier[0]).Cents,
            Average(row => row.Allocated),
            Average(Spent),
            earlier.Count);
    }

    private static (NeedView? Need, DateOnly? DueDate, BillView? Bill) NeedDetails(BudgetComputation c, Guid categoryId)
    {
        var s = c.Snapshot;
        var row = s.NeedRows.FirstOrDefault(n => n.CategoryId == categoryId);
        if (row is not null) return (NeedView.From(row), null, null);
        if (!s.BillByCategory.TryGetValue(categoryId, out var item)) return (null, null, null);

        var dueDate = c.Needs.GetValueOrDefault(categoryId) is BillNeed bill ? bill.NextUnpaid(c.Month) : null;
        // A link to an occurrence before the start is history (it no longer counts), so it is not shown as paid up to.
        var paidUpTo = s.Settlements.LatestSettled(item.Id, c.Month.Last) is { } latest && latest >= item.StartDate ? latest : (DateOnly?)null;
        var billView = new BillView(item.Id, item.AmountCents, ScheduledRules.NextDue(item, s.Settlements, s.Today), paidUpTo);
        return (NeedView.ForBill(item.AmountCents, item.Id), dueDate, billView);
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
        s.Groups.OrderBy(g => g.SortOrder).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<Category> TopLevel(BudgetSnapshot s, Guid groupId) =>
        Ordered(s.Categories.Where(c => c.GroupId == groupId && c.ParentId is null));

    public static IEnumerable<Category> Items(BudgetSnapshot s, Guid parentId) => Ordered(s.Children[parentId]);

    /// <summary>Leaf categories in display order, each with whether it is hidden itself or under a hidden category.</summary>
    public static IEnumerable<(Category Leaf, bool Hidden)> Leaves(BudgetSnapshot s) =>
        Groups(s).SelectMany(g => TopLevel(s, g.Id)).SelectMany(top => s.IsLeaf(top.Id)
            ? [(top, top.IsHidden)]
            : Items(s, top.Id).Select(i => (i, top.IsHidden || i.IsHidden)));

    private static IEnumerable<Category> Ordered(IEnumerable<Category> categories) =>
        categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
}
