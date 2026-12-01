using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Settings;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;
using E = Budgeting.Engine.BudgetMaths;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Budget;

/// <summary>
/// Everything the budget needs from the database, loaded once per request (one query per table, never one per
/// category or month), plus the translation into engine inputs. Holds no budget rules of its own.
/// </summary>
public sealed class BudgetSnapshot
{
    public required DateOnly Today { get; init; }
    public required DayOfWeek Weekday { get; init; }
    public required IReadOnlyList<Account> Accounts { get; init; }
    public required IReadOnlyList<CategoryGroup> Groups { get; init; }
    public required IReadOnlyList<Category> Categories { get; init; }
    public required IReadOnlyList<Allocation> Allocations { get; init; }
    public required IReadOnlyList<Transaction> Transactions { get; init; }
    public required IReadOnlyList<NeedRow> NeedRows { get; init; }
    public required IReadOnlyList<ScheduledItem> ScheduledItems { get; init; }

    private ILookup<Guid, Category>? _children;
    private Dictionary<Guid, ScheduledItem>? _billByCategory;
    private Dictionary<Guid, Engine.Needs.Need>? _needs;

    public YearMonth CurrentMonth => YearMonth.From(Today);

    /// <summary>The same data with one allocation set to a new amount, to see what the change would do before saving it.</summary>
    public BudgetSnapshot WithAllocation(YearMonth month, Guid categoryId, long amountCents) => new()
    {
        Today = Today,
        Weekday = Weekday,
        Accounts = Accounts,
        Groups = Groups,
        Categories = Categories,
        Allocations = Allocations
            .Where(a => !(a.Month == month.Key && a.CategoryId == categoryId))
            .Append(new Allocation { Month = month.Key, CategoryId = categoryId, AmountCents = amountCents })
            .ToList(),
        Transactions = Transactions,
        NeedRows = NeedRows,
        ScheduledItems = ScheduledItems,
    };

    /// <summary>Line items under each category.</summary>
    public ILookup<Guid, Category> Children =>
        _children ??= Categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);

    public bool IsLeaf(Guid categoryId) => !Children[categoryId].Any();

    /// <summary>Each category's active bill. A category has at most one bill.</summary>
    public IReadOnlyDictionary<Guid, ScheduledItem> BillByCategory =>
        _billByCategory ??= ScheduledItems
            .Where(i => i.IsActive && i.Kind == ScheduledKind.Bill && i.CategoryId is not null)
            .GroupBy(i => i.CategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

    public IEnumerable<ScheduledItem> ActivePays => ScheduledItems.Where(i => i.IsActive && i.Kind == ScheduledKind.Pay);

    /// <summary>
    /// Each category's engine need, built once with today as <c>dueFrom</c> (SPEC 2.2). The month's figure never reads
    /// today; what is still to come (<c>NextDue</c>, <c>DueInPeriod</c>, covering money) counts from it.
    /// </summary>
    public IReadOnlyDictionary<Guid, Engine.Needs.Need> Needs => _needs ??= BuildNeeds();

    private Dictionary<Guid, Engine.Needs.Need> BuildNeeds()
    {
        var needs = new Dictionary<Guid, Engine.Needs.Need>();
        foreach (var row in NeedRows)
        {
            var amount = Money.FromCents(row.AmountCents);
            needs[row.CategoryId] = row.Kind == NeedKind.Weekly ? new WeeklyNeed(amount, row.Mode) : new MonthlyNeed(amount, row.Mode);
        }
        foreach (var (categoryId, bill) in BillByCategory)
            needs.TryAdd(categoryId, new BillNeed(Money.FromCents(bill.AmountCents), ScheduleMapping.ToEngine(bill), bill.StartDate, Today, bill.Mode));
        return needs;
    }

    /// <summary>
    /// The engine's inputs. Ledger entries are every row that is not a split parent (split lines and unsplit rows,
    /// both legs of a transfer), so each line of money is counted once.
    /// </summary>
    public E.BudgetInputs ToEngineInputs()
    {
        var splitParents = Transactions.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
        return new E.BudgetInputs(
            Accounts.Select(a => new E.Account(a.Id, KindOf(a.Group), a.Group is AccountGroup.Credit or AccountGroup.Loan ? a.PaymentCategoryId : null)).ToList(),
            Categories.Select(c => new E.Category(c.Id, KindOf(c.Kind), IsLeaf(c.Id))).ToList(),
            Allocations.Select(a => new E.Allocation(YearMonth.FromKey(a.Month), a.CategoryId, Money.FromCents(a.AmountCents))).ToList(),
            Transactions.Where(t => !splitParents.Contains(t.Id)).Select(t => new E.LedgerEntry(
                t.Date, t.AccountId, Money.FromCents(t.AmountCents), t.CategoryId, t.TransferAccountId, t.IsIncome, t.IsStartingBalance)).ToList());
    }

    private static E.AccountKind KindOf(AccountGroup group) => group switch
    {
        AccountGroup.Cash => E.AccountKind.Cash,
        AccountGroup.Credit => E.AccountKind.CreditCard,
        AccountGroup.Loan => E.AccountKind.Loan,
        _ => E.AccountKind.Tracking,
    };

    private static E.CategoryKind KindOf(CategoryKind kind) => kind switch
    {
        CategoryKind.CardPayment => E.CategoryKind.CardPayment,
        CategoryKind.LoanPayment => E.CategoryKind.LoanPayment,
        _ => E.CategoryKind.Normal,
    };
}

public sealed class BudgetSnapshotLoader(AppDbContext db, BudgetSettingsStore settings, TimeProvider clock)
{
    public async Task<BudgetSnapshot> LoadAsync() => new()
    {
        Today = clock.Today(),
        Weekday = (await settings.GetAsync()).WeekCountWeekday,
        Accounts = await db.Set<Account>().AsNoTracking().ToListAsync(),
        Groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync(),
        Categories = await db.Set<Category>().AsNoTracking().ToListAsync(),
        Allocations = await db.Set<Allocation>().AsNoTracking().ToListAsync(),
        Transactions = await db.Set<Transaction>().AsNoTracking().ToListAsync(),
        NeedRows = await db.Set<NeedRow>().AsNoTracking().ToListAsync(),
        ScheduledItems = await db.Set<ScheduledItem>().AsNoTracking().ToListAsync(),
    };

    /// <summary>
    /// A category's Available in today's month, from what is saved (rows and allocations added but not yet saved are not
    /// seen). Zero for a category the engine has no row for.
    /// </summary>
    public async Task<long> AvailableNowAsync(Guid categoryId)
    {
        var snapshot = await LoadAsync();
        var run = BudgetComputation.Run(snapshot, snapshot.CurrentMonth);
        return run.CurrentRows.TryGetValue(categoryId, out var row) ? row.Available.Cents : 0;
    }
}
