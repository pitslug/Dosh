using System.Globalization;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Transactions;

/// <summary>
/// What a register write's category change would move of past months' allocations (owner, 5 December 2026; docs/SPEC.md 4.4
/// "Moving the allocations too"): read from the unit of work the write has built, before its save, and planned and verified by
/// the engine (<see cref="E.CategoryChangeMoves.Plan"/>) against the whole budget as stored, read once. Every whole transaction
/// the change tracker holds is compared as the database has it with how the save would leave it, so the write's preview and the
/// write itself, which run the same code, agree. Changes nothing.
/// </summary>
public sealed class CategoryChangeAllocations(AppDbContext db, BudgetSnapshotLoader loader)
{
    /// <summary>
    /// The moves the pending change makes (only those the calculation proves change no figure), and the past months left out.
    /// One whole-budget read, only when the change touches a row.
    /// </summary>
    public async Task<E.MovesPlan> PendingAsync()
    {
        db.ChangeTracker.DetectChanges();
        var entries = db.ChangeTracker.Entries<Transaction>().ToList();
        if (!entries.Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)) return new E.MovesPlan([], []);

        var snapshot = await loader.LoadAsync();
        var tracked = entries.Select(e => e.Entity.Id).ToHashSet();
        // A stored line of a tracked row that the write did not load belongs to that row's transaction, unchanged.
        var untrackedLines = snapshot.Transactions.Where(t => t.SplitParentId is Guid p && tracked.Contains(p) && !tracked.Contains(t.Id)).ToList();
        var changes = WholeTransactions(entries, untrackedLines);
        if (changes.Count == 0) return new E.MovesPlan([], []);

        var inChanges = tracked.Concat(untrackedLines.Select(t => t.Id)).ToHashSet();
        var storedParents = snapshot.Transactions.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
        var inputs = snapshot.ToEngineInputs();
        var untouched = inputs with
        {
            Entries = snapshot.Transactions.Where(t => !inChanges.Contains(t.Id) && !storedParents.Contains(t.Id)).Select(TransferLegs.EntryOf).ToList(),
        };
        return E.CategoryChangeMoves.Plan(untouched, changes, snapshot.CurrentMonth);
    }

    /// <summary>
    /// The fixed words for a past month whose moves were left out (docs/SPEC.md 4.4): moving its allocations would change a figure,
    /// which happens where card spending meets an overspent category.
    /// </summary>
    public static string LeftOutWords(YearMonth month) =>
        $"{MonthTitle(month)} stays as it is: moving its allocations would change other figures there, such as what a card payment holds.";

    private static string MonthTitle(YearMonth month) =>
        new DateTime(month.Year, month.Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    /// The preview's words for <paramref name="plan"/>: per month, oldest first, what leaves each category and what reaches it; and
    /// each month left out, with its fixed words.
    /// </summary>
    public async Task<AllocationMovesView> DescribeAsync(E.MovesPlan plan)
    {
        var ids = plan.Shifts.Select(s => s.CategoryId).Distinct().ToList();
        var names = await db.Set<Category>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name);
        return new AllocationMovesView(plan.Shifts.GroupBy(s => s.Month).OrderBy(g => g.Key)
            .Select(g => new MovedMonthView(g.Key.ToString(), g
                .Select(s => new MovedCategoryView(s.CategoryId, names.GetValueOrDefault(s.CategoryId) ?? "", s.Change.Cents))
                .OrderBy(c => c.ChangeCents > 0).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.CategoryId)
                .ToList()))
            .ToList())
        {
            LeftOut = plan.LeftOut.Select(m => new LeftOutMonthView(m.ToString(), LeftOutWords(m))).ToList(),
        };
    }

    /// <summary>
    /// The tracked rows as whole transactions (a top-level row with its lines; both legs of a transfer, joined by their pair id
    /// in either image), each as the engine's entries before and after. A split parent is not an entry: its lines are.
    /// </summary>
    private static List<E.ChangedTransaction> WholeTransactions(List<EntityEntry<Transaction>> entries, List<Transaction> untrackedLines)
    {
        var befores = entries.Where(e => e.State != EntityState.Added).Select(e => (Transaction)e.OriginalValues.ToObject()).Concat(untrackedLines).ToList();
        var afters = entries.Where(e => e.State != EntityState.Deleted).Select(e => e.Entity).Concat(untrackedLines).ToList();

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
/// The preview of a category change's allocations (docs/SPEC.md 4.4, "Moving the allocations too"): each past month whose moves
/// the write would make, oldest first, with each category's allocation change (taken out below zero first, then given); and
/// <see cref="LeftOut"/>, each past month whose moves would change a figure, so stays as it is, with fixed words. No months:
/// nothing would move, and the client asks nothing.
/// </summary>
public sealed record AllocationMovesView(IReadOnlyList<MovedMonthView> Months)
{
    public IReadOnlyList<LeftOutMonthView> LeftOut { get; init; } = [];
}

/// <summary>One month of moves, written yyyy-MM.</summary>
public sealed record MovedMonthView(string Month, IReadOnlyList<MovedCategoryView> Changes);

/// <summary>A category's allocation change in the month: less than zero is taken from it, more than zero given to it.</summary>
public sealed record MovedCategoryView(Guid CategoryId, string Name, long ChangeCents);

/// <summary>A past month whose moves are left out, written yyyy-MM, and the words that say why.</summary>
public sealed record LeftOutMonthView(string Month, string Words);
