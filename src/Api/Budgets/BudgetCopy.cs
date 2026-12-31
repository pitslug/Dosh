using System.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Budgets;

/// <summary>What a new budget keeps from another (docs/SPEC.md 4.43): its categories, needs and pays, its payees and rules, or both.</summary>
public sealed record CopyFromInput(Guid? BudgetId, bool? Categories, bool? Payees);

/// <summary>How much a new budget took from another, counts only. <see cref="LeftOut"/> counts needs and pays that could not come.</summary>
public sealed record CopiedCounts(int Groups, int Categories, int Needs, int Pays, int Payees, int Rules, int LeftOut);

/// <summary>
/// A budget's categories, needs, pays, payees and rules as plain names, words and numbers (docs/SPEC.md 4.43). The source's
/// ids are kept only as <c>Key</c>s that link rows inside the template; nothing here is an entity or names a tracked row.
/// </summary>
public sealed record BudgetTemplate(
    DayOfWeek? Weekday,
    IReadOnlyList<BudgetTemplate.Group> Groups,
    IReadOnlyList<BudgetTemplate.Category> Categories,
    IReadOnlyList<BudgetTemplate.Need> Needs,
    IReadOnlyList<BudgetTemplate.Item> Scheduled,
    IReadOnlyList<BudgetTemplate.Payee> Payees,
    IReadOnlyList<BudgetTemplate.Rule> Rules,
    int LeftOut)
{
    public sealed record Group(Guid Key, string Name, int SortOrder);

    public sealed record Category(Guid Key, Guid GroupKey, Guid? ParentKey, string Name, CategoryPriority Priority, int SortOrder, bool IsHidden, bool IsMonthlyBuffer);

    public sealed record Need(Guid CategoryKey, NeedKind Kind, long AmountCents, NeedMode Mode);

    /// <summary>A need by a date (<see cref="CategoryKey"/> set) or a pay (null).</summary>
    public sealed record Item(Guid? CategoryKey, ScheduledKind Kind, string Name, long AmountCents, NeedMode Mode, DateOnly StartDate, bool IsActive,
        SchedulePatternKind Pattern, DateOnly? Anchor, DateOnly? SaveFrom, int? EveryN, int? DayOfMonth, int? SecondDayOfMonth, WeekOfMonth? Nth,
        DayOfWeek? Weekday, int OffsetDays, WeekendRule WeekendRule);

    public sealed record PayeeName(string Name, string NormalisedName);

    public sealed record Payee(Guid Key, string Name, CategoryChoice CategoryChoice, IReadOnlyList<PayeeName> Names);

    public sealed record Rule(Guid PayeeKey, PayeeRuleKind Kind, string Text, string NormalisedText);

    public CopiedCounts Counts => new(Groups.Count, Categories.Count, Needs.Count + Scheduled.Count(s => s.Kind == ScheduledKind.Bill),
        Scheduled.Count(s => s.Kind == ScheduledKind.Pay), Payees.Count, Rules.Count, LeftOut);
}

/// <summary>
/// A new budget from another (docs/SPEC.md 4.43): one reader and one writer, each in a scope of its own, so a request still works
/// in one budget. <see cref="ReadAsync"/> reads the source read only into a <see cref="BudgetTemplate"/>; <see cref="WriteAsync"/>
/// writes it, with the new budget, in one save. No row, id or tracked entity crosses between the two scopes, and the request's
/// own <see cref="CurrentBudget"/> is never set.
/// </summary>
public static class BudgetCopy
{
    /// <summary>The tag on the reader's query of needs, so a test can land a write between two of its reads.</summary>
    public const string NeedsTag = "BudgetCopy.Needs";

    /// <summary>
    /// Reads the source in a scope of its own, set read only to it, inside one snapshot transaction (RepeatableRead; on sqlite a
    /// deferred transaction, which takes no write lock), checking inside it that the source still exists. Null when it does not.
    /// What the categories tick brings is judged here: payment categories and a group holding only them stay behind, and a need
    /// or pay comes only as the budget reads it, readable, within bounds and allowed on its category in the template; everything
    /// else is counted in <see cref="BudgetTemplate.LeftOut"/>, never refused.
    /// </summary>
    public static async Task<BudgetTemplate?> ReadAsync(IServiceProvider services, Guid sourceId, bool categories, bool payees, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().SetReadOnly(sourceId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var today = scope.ServiceProvider.GetRequiredService<TimeProvider>().Today();

        await using var transaction = await SqliteFile.BeginReadAsync(db.Database, IsolationLevel.RepeatableRead);
        var weekday = await db.Set<Budget>().Where(b => b.Id == sourceId).Select(b => (DayOfWeek?)b.WeekCountWeekday).SingleOrDefaultAsync(ct);
        if (weekday is null) return null;

        var template = new BudgetTemplate(null, [], [], [], [], [], [], 0);
        if (categories)
        {
            var groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync(ct);
            var cats = await db.Set<Categories.Category>().AsNoTracking().ToListAsync(ct);
            var needRows = await db.Set<NeedRow>().AsNoTracking().TagWith(NeedsTag).ToListAsync(ct);
            var items = await db.Set<ScheduledItem>().AsNoTracking().ToListAsync(ct);
            template = TakeCategories(template with { Weekday = weekday }, groups, cats, needRows, items, today);
        }
        if (payees)
        {
            var kept = await db.Set<Payee>().AsNoTracking().Where(p => !p.IsProvisional).ToListAsync(ct);
            var names = await db.Set<PayeeName>().AsNoTracking().ToListAsync(ct);
            var rules = await db.Set<PayeeRule>().AsNoTracking().ToListAsync(ct);
            template = TakePayees(template, kept, names, rules);
        }
        await transaction.CommitAsync();
        return template;
    }

    /// <summary>The categories tick (docs/SPEC.md 4.43, "What comes with categories"), over the source's rows. Pure.</summary>
    internal static BudgetTemplate TakeCategories(BudgetTemplate template, List<CategoryGroup> groups, List<Categories.Category> cats,
        List<NeedRow> needRows, List<ScheduledItem> items, DateOnly today)
    {
        // Every category but payment ones; a line item comes under its parent, so only when its parent comes.
        var byId = cats.ToDictionary(c => c.Id);
        var kept = cats.Where(c => c.Kind == CategoryKind.Normal && (c.ParentId is not Guid p || byId.TryGetValue(p, out var parent) && parent.Kind == CategoryKind.Normal && parent.ParentId is null))
            .ToDictionary(c => c.Id);
        var keptGroups = groups.Where(g => g.SystemKind is null || kept.Values.Any(c => c.GroupId == g.Id)).ToDictionary(g => g.Id);
        foreach (var c in kept.Values.Where(c => !keptGroups.ContainsKey(c.GroupId)).ToList()) kept.Remove(c.Id);
        foreach (var c in kept.Values.Where(c => c.ParentId is Guid p && !kept.ContainsKey(p)).ToList()) kept.Remove(c.Id);
        var parents = kept.Values.Where(c => c.ParentId is not null).Select(c => c.ParentId!.Value).ToHashSet();

        var leftOut = 0;
        // Needs exactly as the budget reads them: readable rows only, a Need row wins over a need by a date (OneNeed.ShownByCategory).
        var readableRows = needRows.Where(StoredShapes.IsReadable).ToList();
        leftOut += needRows.Count - readableRows.Count;
        var bills = items.Where(i => i.Kind == ScheduledKind.Bill).ToList();
        var withRow = readableRows.Select(r => r.CategoryId).ToHashSet();
        leftOut += bills.Count(b => !StoredShapes.IsReadable(b) && !(b.CategoryId is Guid c && withRow.Contains(c)));
        var shown = OneNeed.ShownByCategory(bills.Where(StoredShapes.IsReadable), readableRows);

        // Judged as the write would, the savings rule included (docs/SPEC.md 4.46); a null mode is a need by a date.
        bool MayHold(Guid categoryId, NeedMode? mode, long amountCents) =>
            kept.TryGetValue(categoryId, out var c) && OneNeed.WhyCannotTake(c.IsMonthlyBuffer, c.Kind, parents.Contains(c.Id)) is null
            && SavingsRule.Refusal(c.Priority, c.Kind, byDate: mode is null, mode, amountCents) is null;

        var needs = new List<BudgetTemplate.Need>();
        foreach (var row in readableRows)
        {
            if (MayHold(row.CategoryId, row.Mode, row.AmountCents) && InBounds(row.AmountCents)) needs.Add(new(row.CategoryId, row.Kind, row.AmountCents, row.Mode));
            else leftOut++;
        }
        var scheduled = new List<BudgetTemplate.Item>();
        foreach (var (categoryId, bill) in shown)
        {
            // A loan's repayment comes with the loan when it is added (4.43), so it is not one that could not be copied.
            if (byId.TryGetValue(categoryId, out var owner) && owner.Kind == CategoryKind.LoanPayment) continue;
            if (MayHold(categoryId, null, 0) && ScheduledCopy(bill, CategoryKind.Normal, today) is { } copy) scheduled.Add(copy);
            else leftOut++;
        }
        foreach (var pay in items.Where(i => i.Kind != ScheduledKind.Bill))
        {
            if (StoredShapes.IsReadable(pay) && pay.Kind == ScheduledKind.Pay && ScheduledCopy(pay, null, today) is { } copy) scheduled.Add(copy with { CategoryKey = null });
            else leftOut++;
        }

        return template with
        {
            Groups = keptGroups.Values.Select(g => new BudgetTemplate.Group(g.Id, g.Name, g.SortOrder)).ToList(),
            // Critical savings whose amount did not come across is flexible: critical must have one (docs/SPEC.md 4.46).
            Categories = kept.Values.Select(c => new BudgetTemplate.Category(c.Id, c.GroupId, c.ParentId, c.Name,
                needs.Any(n => n.CategoryKey == c.Id) ? c.Priority : SavingsRule.WithNoAmount(c.Priority), c.SortOrder, c.IsHidden, c.IsMonthlyBuffer)).ToList(),
            Needs = needs,
            Scheduled = scheduled,
            LeftOut = template.LeftOut + leftOut,
        };
    }

    /// <summary>
    /// A readable need by a date or pay as it comes, or null when it cannot: out of bounds, a schedule the engine refuses, a one-off
    /// whose date has passed, or a one-off that, with its save-from month moved to today's month, fails the one-off rule.
    /// </summary>
    private static BudgetTemplate.Item? ScheduledCopy(ScheduledItem item, CategoryKind? categoryKind, DateOnly today)
    {
        if (!InBounds(item.AmountCents) || !InBounds(item.StartDate) || item.Anchor is { } a && !InBounds(a) || item.SaveFrom is { } s && !InBounds(s)) return null;
        if (item.EveryN is { } n && (n < 1 || n > (item.Pattern == SchedulePatternKind.EveryNWeeks ? ScheduleMapping.MaxEveryNWeeks : ScheduleMapping.MaxEveryNMonths))) return null;
        try
        {
            if (ScheduleMapping.TryToEngine(item) is null) return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        var saveFrom = item.SaveFrom;
        if (item.Pattern == SchedulePatternKind.Once)
        {
            if (item.Anchor is not { } date || date < today) return null;
            var thisMonth = YearMonth.From(today).First;
            if (saveFrom is null || saveFrom < thisMonth) saveFrom = thisMonth;
        }
        var copy = new ScheduledItem
        {
            Kind = item.Kind, Name = item.Name, AmountCents = item.AmountCents, Mode = item.Mode, StartDate = item.StartDate, Pattern = item.Pattern,
            Anchor = item.Anchor, SaveFrom = saveFrom, EveryN = item.EveryN, DayOfMonth = item.DayOfMonth, SecondDayOfMonth = item.SecondDayOfMonth, Nth = item.Nth,
            Weekday = item.Weekday, OffsetDays = item.OffsetDays, WeekendRule = item.WeekendRule,
        };
        if (ScheduledRules.OneOffRefusal(copy, categoryKind) is not null) return null;
        return new BudgetTemplate.Item(item.CategoryId, item.Kind, item.Name, item.AmountCents, item.Mode, item.StartDate, item.IsActive, item.Pattern,
            item.Anchor, saveFrom, item.EveryN, item.DayOfMonth, item.SecondDayOfMonth, item.Nth, item.Weekday, item.OffsetDays, item.WeekendRule);
    }

    private static bool InBounds(long cents) => cents >= 0 && AmountBounds.Holds(cents);

    private static bool InBounds(DateOnly date) => date >= DateBounds.Min && date <= DateBounds.Max;

    /// <summary>The payees tick (docs/SPEC.md 4.43, "What comes with payees"), over the source's rows. Pure.</summary>
    internal static BudgetTemplate TakePayees(BudgetTemplate template, List<Payee> payees, List<PayeeName> names, List<PayeeRule> rules)
    {
        var kept = payees.ToDictionary(p => p.Id);
        var namesOf = names.Where(n => kept.ContainsKey(n.PayeeId)).ToLookup(n => n.PayeeId);
        return template with
        {
            Payees = kept.Values.Select(p => new BudgetTemplate.Payee(p.Id, p.Name, CategoryChoices.Effective(p.CategoryChoice),
                namesOf[p.Id].Select(n => new BudgetTemplate.PayeeName(n.Name, n.NormalisedName)).ToList())).ToList(),
            Rules = rules.Where(r => kept.ContainsKey(r.PayeeId) && Enum.IsDefined(r.Kind))
                .Select(r => new BudgetTemplate.Rule(r.PayeeId, r.Kind, r.Text, r.NormalisedText)).ToList(),
        };
    }

    /// <summary>
    /// Writes the template and the new budget in a scope of its own whose current budget is the new one, in one save: every row
    /// gets a new id and every link is to a row written in the same save. Called only from POST <c>/budgets</c>
    /// (<c>BudgetCopyTests</c>). It is the named exception to the rules of docs/SPEC.md 4.9, 4.10 and 4.15 that 4.43 lists: it
    /// writes budget data outside <c>/api/budgets/{budgetId}</c>, sets <see cref="Categories.Category.IsMonthlyBuffer"/> outside
    /// <c>CategoryService</c>, writes needs and needs by a date outside the need window and <c>OneNeed</c>'s transaction, and sets
    /// <c>ParentId</c> without raising <c>ItemsVersion</c>. Safe because nobody can see or write the new budget until this save
    /// commits, and it holds no account. A failed save throws and leaves nothing behind.
    /// </summary>
    public static async Task WriteAsync(IServiceProvider services, Budget budget, BudgetTemplate template, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budget.Id);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();

        if (template.Weekday is { } weekday) budget.WeekCountWeekday = weekday;
        db.Add(budget);
        var groups = template.Groups.ToDictionary(g => g.Key, _ => Guid.NewGuid());
        var cats = template.Categories.ToDictionary(c => c.Key, _ => Guid.NewGuid());
        var payees = template.Payees.ToDictionary(p => p.Key, _ => Guid.NewGuid());

        db.AddRange(template.Groups.Select(g => new CategoryGroup { Id = groups[g.Key], Name = g.Name, SortOrder = g.SortOrder }));
        db.AddRange(template.Categories.Select(c => new Categories.Category
        {
            Id = cats[c.Key], GroupId = groups[c.GroupKey], ParentId = c.ParentKey is Guid p ? cats[p] : null, Name = c.Name, Kind = CategoryKind.Normal,
            Priority = c.Priority, SortOrder = c.SortOrder, IsHidden = c.IsHidden, IsMonthlyBuffer = c.IsMonthlyBuffer,
        }));
        db.AddRange(template.Needs.Select(n => new NeedRow { CategoryId = cats[n.CategoryKey], Kind = n.Kind, AmountCents = n.AmountCents, Mode = n.Mode }));
        db.AddRange(template.Scheduled.Select(s => new ScheduledItem
        {
            Kind = s.Kind, Name = s.Name, AmountCents = s.AmountCents, CategoryId = s.CategoryKey is Guid c ? cats[c] : null, Mode = s.Mode,
            StartDate = s.StartDate, IsActive = s.IsActive, Pattern = s.Pattern, Anchor = s.Anchor, SaveFrom = s.SaveFrom, EveryN = s.EveryN,
            DayOfMonth = s.DayOfMonth, SecondDayOfMonth = s.SecondDayOfMonth, Nth = s.Nth, Weekday = s.Weekday, OffsetDays = s.OffsetDays, WeekendRule = s.WeekendRule,
        }));
        db.AddRange(template.Payees.Select(p => new Payee { Id = payees[p.Key], Name = p.Name, CategoryChoice = p.CategoryChoice }));
        db.AddRange(template.Payees.SelectMany(p => p.Names.Select(n => new PayeeName { PayeeId = payees[p.Key], Name = n.Name, NormalisedName = n.NormalisedName })));
        db.AddRange(template.Rules.Select(r => new PayeeRule { PayeeId = payees[r.PayeeKey], Kind = r.Kind, Text = r.Text, NormalisedText = r.NormalisedText, CreatedAt = now }));
        await db.SaveChangesAsync(ct);
    }
}
