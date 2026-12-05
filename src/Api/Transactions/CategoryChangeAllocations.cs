using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Transactions;

/// <summary>
/// What a register write's category change would move of past months' allocations (owner, 5 December 2026; docs/SPEC.md 4.4
/// "Moving the allocations too"): read from the unit of work the write has built, before its save, and judged by the engine
/// (<see cref="E.CategoryChangeMoves"/>). Every whole transaction the change tracker holds is compared as the database has it
/// with how the save would leave it, so the write's preview and the write itself, which run the same code, agree. Reads
/// accounts and categories, never the whole budget, and changes nothing.
/// </summary>
public sealed class CategoryChangeAllocations(AppDbContext db, TimeProvider clock)
{
    /// <summary>The allocation changes, per past month and category, the pending change moves with its spending.</summary>
    public async Task<IReadOnlyList<E.AllocationShift>> PendingAsync()
    {
        db.ChangeTracker.DetectChanges();
        var entries = db.ChangeTracker.Entries<Transaction>().ToList();
        if (!entries.Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)) return [];
        var changes = WholeTransactions(entries);
        if (changes.Count == 0) return [];

        var accounts = (await db.Set<Account>().AsNoTracking().ToListAsync()).Select(BudgetSnapshot.EngineAccount).ToList();
        var categories = await db.Set<Category>().AsNoTracking().Select(c => new { c.Id, c.Kind, c.ParentId }).ToListAsync();
        var parents = categories.Where(c => c.ParentId is not null).Select(c => c.ParentId!.Value).ToHashSet();
        return E.CategoryChangeMoves.For(accounts,
            categories.Select(c => new E.Category(c.Id, BudgetSnapshot.KindOf(c.Kind), !parents.Contains(c.Id))).ToList(),
            changes, YearMonth.From(clock.Today()));
    }

    /// <summary>The preview's words for <paramref name="shifts"/>: per month, oldest first, what leaves each category and what reaches it.</summary>
    public async Task<AllocationMovesView> DescribeAsync(IReadOnlyList<E.AllocationShift> shifts)
    {
        var ids = shifts.Select(s => s.CategoryId).Distinct().ToList();
        var names = await db.Set<Category>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name);
        return new AllocationMovesView(shifts.GroupBy(s => s.Month).OrderBy(g => g.Key)
            .Select(g => new MovedMonthView(g.Key.ToString(), g
                .Select(s => new MovedCategoryView(s.CategoryId, names.GetValueOrDefault(s.CategoryId) ?? "", s.Change.Cents))
                .OrderBy(c => c.ChangeCents > 0).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.CategoryId)
                .ToList()))
            .ToList());
    }

    /// <summary>
    /// The tracked rows as whole transactions (a top-level row with its lines; both legs of a transfer, joined by their pair id
    /// in either image), each as the engine's entries before and after. A split parent is not an entry: its lines are.
    /// </summary>
    private static List<E.ChangedTransaction> WholeTransactions(List<EntityEntry<Transaction>> entries)
    {
        var befores = entries.Where(e => e.State != EntityState.Added).Select(e => (Transaction)e.OriginalValues.ToObject()).ToList();
        var afters = entries.Where(e => e.State != EntityState.Deleted).Select(e => e.Entity).ToList();

        var root = new Dictionary<Guid, Guid>();
        Guid Find(Guid x)
        {
            while (root.TryGetValue(x, out var up) && up != x) x = up;
            return x;
        }
        void Join(Guid a, Guid b)
        {
            var (ra, rb) = (Find(a), Find(b));
            root.TryAdd(ra, ra);
            root.TryAdd(rb, rb);
            if (ra != rb) root[rb] = ra;
        }
        foreach (var t in befores.Concat(afters))
        {
            var top = t.SplitParentId ?? t.Id;
            Join(top, top);
            if (t.SplitParentId is null && t.TransferPairId is Guid pair) Join(top, pair);
        }

        static List<Transaction> Entries(List<Transaction> rows)
        {
            var parents = rows.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
            return rows.Where(t => !parents.Contains(t.Id)).ToList();
        }
        var before = Entries(befores).ToLookup(t => Find(t.SplitParentId ?? t.Id));
        var after = Entries(afters).ToLookup(t => Find(t.SplitParentId ?? t.Id));
        return before.Select(g => g.Key).Union(after.Select(g => g.Key))
            .Select(key => new E.ChangedTransaction(before[key].Select(TransferLegs.EntryOf).ToList(), after[key].Select(TransferLegs.EntryOf).ToList()))
            .ToList();
    }
}

/// <summary>
/// The preview of a category change's allocations (docs/SPEC.md 4.4, "Moving the allocations too"): each past month the change
/// reaches, oldest first, with each category's allocation change (taken out below zero first, then given), as the write would make
/// it now. No months: nothing would move, and the client asks nothing.
/// </summary>
public sealed record AllocationMovesView(IReadOnlyList<MovedMonthView> Months)
{
    public static readonly AllocationMovesView None = new([]);
}

/// <summary>One month of moves, written yyyy-MM.</summary>
public sealed record MovedMonthView(string Month, IReadOnlyList<MovedCategoryView> Changes);

/// <summary>A category's allocation change in the month: less than zero is taken from it, more than zero given to it.</summary>
public sealed record MovedCategoryView(Guid CategoryId, string Name, long ChangeCents);
