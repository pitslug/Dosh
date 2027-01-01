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

    /// <summary>The months each category's need is snoozed for (docs/SPEC.md 4.47).</summary>
    public IReadOnlySet<(Guid CategoryId, YearMonth Month)> Snoozes { get; init; } = new HashSet<(Guid, YearMonth)>();

    private ILookup<Guid, Category>? _children;
    private Dictionary<Guid, ScheduledItem>? _billByCategory;
    private Dictionary<Guid, Engine.Needs.Need>? _needs;

    public YearMonth CurrentMonth => YearMonth.From(Today);

    /// <summary>Line items under each category.</summary>
    public ILookup<Guid, Category> Children =>
        _children ??= Categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);

    public bool IsLeaf(Guid categoryId) => !Children[categoryId].Any();

    /// <summary>
    /// Each category's active bill. A category has at most one need: should several bills be stored, <see cref="OneNeed.Keep"/>
    /// chooses, and a category with a Need row has none here (the Need row wins).
    /// </summary>
    public IReadOnlyDictionary<Guid, ScheduledItem> BillByCategory =>
        _billByCategory ??= OneNeed.ShownByCategory(ScheduledItems.Where(StoredShapes.IsReadable), NeedRows)
            .Where(x => x.Value.IsActive)
            .ToDictionary(x => x.Key, x => x.Value);

    public IEnumerable<ScheduledItem> ActivePays => ScheduledItems.Where(i => i.IsActive && i.Kind == ScheduledKind.Pay && StoredShapes.IsReadable(i));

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
            // The loader leaves unreadable rows out (StoredShapes); a snapshot built another way skips them here, never throws.
            if (!StoredShapes.IsReadable(row)) continue;
            var amount = Money.FromCents(row.AmountCents);
            needs[row.CategoryId] = row.Kind switch
            {
                NeedKind.Weekly => new WeeklyNeed(amount, row.Mode),
                NeedKind.Fortnightly => new FortnightlyNeed(amount, row.Mode),
                NeedKind.Monthly => new MonthlyNeed(amount, row.Mode),
                _ => throw new InvalidOperationException($"A stored need has an unknown kind: {row.Kind}."),
            };
        }
        foreach (var (categoryId, bill) in BillByCategory)
            if (ScheduleMapping.TryToEngine(bill) is { } schedule)
                // The save-from month goes only with a one-off; a readable item holds one exactly then (StoredShapes).
                needs.TryAdd(categoryId, new BillNeed(Money.FromCents(bill.AmountCents), schedule, bill.StartDate, Today, bill.Mode,
                    bill.Pattern == SchedulePatternKind.Once && bill.SaveFrom is { } saveFrom ? YearMonth.From(saveFrom) : null));

        // The monthly buffer's need, synthesised only while it is in effect (docs/SPEC.md 2.2). In effect means it has no
        // stored need, so nothing above is replaced.
        _bufferCounted = [];
        if (Buffer is { InEffect: true } buffer)
        {
            _bufferCounted = MonthlyBufferRule.Counted(this, needs, buffer.Category.Id);
            needs[buffer.Category.Id] = new BufferNeed(_bufferCounted.Select(x => x.Need));
        }
        return needs;
    }

    private BufferState? _buffer;
    private bool _bufferJudged;
    private List<(Guid CategoryId, Engine.Needs.Need Need)>? _bufferCounted;

    private HashSet<Guid>? _goals;

    /// <summary>
    /// Whether the category is flexible savings (<see cref="SavingsRule.IsGoal"/>): its need is a goal, so nothing that judges what is
    /// owed (Underfunded, fund until next pay, the Runway, funded ahead, the buffer) counts it. Never the monthly buffer in effect,
    /// whose need is worked out from other needs, whatever its category's priority.
    /// </summary>
    public bool IsGoal(Guid categoryId) => (_goals ??= Categories.Where(c => SavingsRule.IsGoal(c.Priority) && !(Buffer is { InEffect: true } b && b.Category.Id == c.Id)).Select(c => c.Id).ToHashSet()).Contains(categoryId);

    /// <summary>
    /// Whether the category's need is snoozed for the month: that month it is not underfunded and nothing funds it unasked. Its Needed,
    /// the coming-up strip, the Runway, funded ahead and the buffer's sum read the need as ever. The monthly buffer in effect is never
    /// snoozed: its month's figure is what the other needs leave over, not a bill that can wait.
    /// </summary>
    public bool IsSnoozed(Guid categoryId, YearMonth month) => Snoozes.Contains((categoryId, month)) && !(Buffer is { InEffect: true } b && b.Category.Id == categoryId);

    /// <summary>The nominated monthly buffer and whether it is in effect (<see cref="MonthlyBufferRule.Judge"/>), or null when none is nominated.</summary>
    public BufferState? Buffer
    {
        get
        {
            if (!_bufferJudged) (_buffer, _bufferJudged) = (MonthlyBufferRule.Judge(this), true);
            return _buffer;
        }
    }

    /// <summary>The needs the buffer counts, in budget order, with their categories; empty when it is not in effect.</summary>
    public IReadOnlyList<(Guid CategoryId, Engine.Needs.Need Need)> BufferCounted
    {
        get
        {
            _ = Needs;
            return _bufferCounted!;
        }
    }

    /// <summary>
    /// The engine's inputs. Ledger entries are every row that is not a split parent (split lines and unsplit rows,
    /// both legs of a transfer), so each line of money is counted once.
    /// </summary>
    public E.BudgetInputs ToEngineInputs()
    {
        var splitParents = Transactions.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
        return new E.BudgetInputs(
            Accounts.Select(EngineAccount).ToList(),
            Categories.Select(c => new E.Category(c.Id, KindOf(c.Kind), IsLeaf(c.Id))).ToList(),
            Allocations.Select(a => new E.Allocation(YearMonth.FromKey(a.Month), a.CategoryId, Money.FromCents(a.AmountCents))).ToList(),
            Transactions.Where(t => !splitParents.Contains(t.Id)).Select(TransferLegs.EntryOf).ToList());
    }

    /// <summary>An account as the engine reads it.</summary>
    internal static E.Account EngineAccount(Account a) =>
        new(a.Id, KindOf(a.Group), a.Group is AccountGroup.Credit or AccountGroup.Loan ? a.PaymentCategoryId : null);

    private static E.AccountKind KindOf(AccountGroup group) => group switch
    {
        AccountGroup.Cash => E.AccountKind.Cash,
        AccountGroup.Credit => E.AccountKind.CreditCard,
        AccountGroup.Loan => E.AccountKind.Loan,
        _ => E.AccountKind.Tracking,
    };

    internal static E.CategoryKind KindOf(CategoryKind kind) => kind switch
    {
        CategoryKind.CardPayment => E.CategoryKind.CardPayment,
        CategoryKind.LoanPayment => E.CategoryKind.LoanPayment,
        _ => E.CategoryKind.Normal,
    };
}

public sealed class BudgetSnapshotLoader(AppDbContext db, BudgetSettingsStore settings, TimeProvider clock, ILoggerFactory loggers)
{
    /// <summary>Tags the first query of each whole-budget load, so a test can count the loads.</summary>
    public const string LoadTag = "budget snapshot: load the whole budget";

    /// <summary>
    /// The whole budget. A need or scheduled item holding a word the app does not know is left out, logged by type and id
    /// (<see cref="StoredShapes"/>), so one such row never breaks a budget read.
    /// </summary>
    public async Task<BudgetSnapshot> LoadAsync()
    {
        var log = loggers.CreateLogger(Logging.AppEvents.BudgetCategory);
        return new()
        {
            Today = clock.Today(),
            Weekday = (await settings.GetAsync()).WeekCountWeekday,
            Accounts = await db.Set<Account>().TagWith(LoadTag).AsNoTracking().ToListAsync(),
            Groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync(),
            Categories = await db.Set<Category>().AsNoTracking().ToListAsync(),
            Allocations = await db.Set<Allocation>().AsNoTracking().ToListAsync(),
            Transactions = await db.Set<Transaction>().AsNoTracking().ToListAsync(),
            NeedRows = StoredShapes.Readable(await db.Set<NeedRow>().AsNoTracking().ToListAsync(), log),
            ScheduledItems = StoredShapes.Readable(await db.Set<ScheduledItem>().AsNoTracking().ToListAsync(), log),
            Snoozes = (await db.Set<NeedSnooze>().AsNoTracking().ToListAsync()).Select(s => (s.CategoryId, YearMonth.FromKey(s.Month))).ToHashSet(),
        };
    }

    /// <summary>
    /// What every category holds from today's month on, from what is saved (rows and allocations added but not yet saved
    /// are not seen). One whole-budget read and one engine run.
    /// </summary>
    public async Task<MoneyAhead> MoneyAheadAsync() => BudgetComputation.CalculateMoneyAhead(await LoadAsync());
}

/// <summary>
/// For each category, the first month from today's month to the last month with data (transactions or allocations) whose
/// Available is not zero, with that Available. A category that holds nothing in every one of those months is absent; after
/// the last month with data nothing changes, so nothing later can hold money either.
/// </summary>
public sealed class MoneyAhead(IReadOnlyDictionary<Guid, (YearMonth Month, long Cents)> firstHeld, YearMonth currentMonth)
{
    public YearMonth CurrentMonth { get; } = currentMonth;

    public (YearMonth Month, long Cents)? FirstHeld(Guid categoryId) => firstHeld.TryGetValue(categoryId, out var held) ? held : null;
}

/// <summary>
/// Reads <see cref="MoneyAhead"/> at most once, on first use, so code closing several accounts (an import) reads the whole
/// budget once: closing changes no Available.
/// </summary>
public sealed class MoneyAheadOnce(BudgetSnapshotLoader loader)
{
    private MoneyAhead? _money;

    public async Task<MoneyAhead> GetAsync() => _money ??= await loader.MoneyAheadAsync();
}
