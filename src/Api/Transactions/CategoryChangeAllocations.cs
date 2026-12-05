using System.Globalization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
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
public sealed class CategoryChangeAllocations(AppDbContext db, BudgetSnapshotLoader loader, TimeProvider clock, ILoggerFactory loggers, BudgetService budget)
{
    /// <summary>Tags the queries the proposal makes (accounts, categories, a tracked row's lines), so a test can count them.</summary>
    public const string ProposalTag = "category change: propose allocation moves";

    /// <summary>
    /// The moves the pending change makes (only those the calculation proves change no figure), the past months left out, and the
    /// past months whose moves the write would refuse. Those are found first, month by month, with the write's own check
    /// (<see cref="BudgetService.CheckCategoryChangeMovesAsync"/>), and excluded from the plan: nothing moves for them, they are
    /// not verified with the other months, and nothing refuses for them. The preview and the write both plan here, so a Yes moves
    /// exactly what the preview named. Nothing is read when no row it touches is dated before this month; accounts and categories
    /// only, to propose; the whole budget, once, only when a month is left to verify.
    /// </summary>
    public async Task<PendingMoves> PendingAsync()
    {
        if (await ProposeAsync() is not var (proposal, inChanges) || proposal.IsEmpty) return new PendingMoves(new E.MovesPlan([], []), []);
        var refused = new List<RefusedMonth>();
        foreach (var month in proposal.Proposed.GroupBy(s => s.Month))
        {
            try
            {
                await budget.CheckCategoryChangeMovesAsync(month.ToList(), hold: false);
            }
            catch (ApiProblem problem)
            {
                refused.Add(new RefusedMonth(month.Key, problem.Message));
            }
        }
        var excluded = refused.Select(r => r.Month).ToHashSet();
        if (proposal.Proposed.All(s => excluded.Contains(s.Month))) return new PendingMoves(new E.MovesPlan([], []), refused);
        var snapshot = await loader.LoadAsync();
        var storedParents = snapshot.Transactions.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
        var untouched = snapshot.ToEngineInputs() with
        {
            Entries = snapshot.Transactions.Where(t => !inChanges.Contains(t.Id) && !storedParents.Contains(t.Id)).Select(TransferLegs.EntryOf).ToList(),
        };
        return new PendingMoves(E.CategoryChangeMoves.Verify(proposal, untouched, excluded), refused);
    }

    /// <summary>
    /// Whether the pending change proposes moving any past month's allocation, from accounts and categories alone: what a tick or a
    /// bulk clear or unclear, which never moves allocations, reports as having left them where they were.
    /// </summary>
    public async Task<bool> WouldMoveAsync() => await ProposeAsync() is var (proposal, _) && !proposal.IsEmpty;

    /// <summary>
    /// The proposal for the pending change and the ids of every row in it, or null when it touches no row dated before this month
    /// (then nothing is read).
    /// </summary>
    private async Task<(E.MovesProposal Proposal, HashSet<Guid> InChanges)?> ProposeAsync()
    {
        db.ChangeTracker.DetectChanges();
        var entries = db.ChangeTracker.Entries<Transaction>().ToList();
        if (!entries.Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)) return null;
        var thisMonth = YearMonth.From(clock.Today());
        var firstDay = new DateOnly(thisMonth.Year, thisMonth.Month, 1);
        bool Past(EntityEntry<Transaction> e) =>
            (e.State != EntityState.Added && e.Property(t => t.Date).OriginalValue < firstDay) || (e.State != EntityState.Deleted && e.Entity.Date < firstDay);
        if (!entries.Any(Past)) return null;

        var tracked = entries.Select(e => e.Entity.Id).ToHashSet();
        var parents = tracked.ToList();
        // A stored line of a tracked row that the write did not load belongs to that row's transaction, unchanged.
        var untrackedLines = (await db.Set<Transaction>().TagWith(ProposalTag).AsNoTracking()
            .Where(t => t.SplitParentId != null && parents.Contains(t.SplitParentId.Value)).ToListAsync())
            .Where(t => !tracked.Contains(t.Id)).ToList();
        var changes = WholeTransactions(entries, untrackedLines);
        var accounts = (await db.Set<Account>().TagWith(ProposalTag).AsNoTracking().ToListAsync()).Select(BudgetSnapshot.EngineAccount).ToList();
        var categories = await db.Set<Category>().TagWith(ProposalTag).AsNoTracking().Select(c => new { c.Id, c.Kind, c.ParentId }).ToListAsync();
        var withItems = categories.Where(c => c.ParentId is not null).Select(c => c.ParentId!.Value).ToHashSet();
        E.MovesProposal proposal;
        try
        {
            proposal = E.CategoryChangeMoves.Propose(accounts,
                categories.Select(c => new E.Category(c.Id, BudgetSnapshot.KindOf(c.Kind), !withItems.Contains(c.Id))).ToList(), changes, thisMonth);
        }
        catch (ArgumentException e) when (e.GetType() == typeof(ArgumentException))
        {
            // A stored row the engine refuses (old data no write path makes, such as card spending on a payment category) moves
            // nothing: the write that touches it goes ahead as without, and its own rules judge the row. Only the engine's own
            // refusal is caught (never a subclass, such as a null argument); the warning carries a count and the type only.
            Logging.AppEvents.AllocationMovesNotProposed(loggers.CreateLogger(Logging.AppEvents.BudgetCategory), changes.Count, e.GetType().Name);
            return null;
        }
        return (proposal, tracked.Concat(untrackedLines.Select(t => t.Id)).ToHashSet());
    }

    /// <summary>
    /// The fixed words for a past month whose moves were left out (docs/SPEC.md 4.4): moving its allocations would change a figure,
    /// which happens where card spending meets an overspent category.
    /// </summary>
    public static string LeftOutWords(YearMonth month) =>
        $"{MonthTitle(month)}'s allocations were left where they were: moving them would change other figures there, such as what a card payment holds.";

    /// <summary>
    /// The words for a month whose moves the write would refuse (docs/SPEC.md 4.4): the refusal's own words, then, in the preview
    /// (the question), that No still makes the category change; in the answer after a Yes, that the allocations stay where they are.
    /// Nothing refuses for such a month.
    /// </summary>
    public static string RefusedWords(YearMonth month, string refusal, RefusedForm form) =>
        $"{MonthTitle(month)}'s allocations can't be moved. {refusal} " +
        (form == RefusedForm.Question ? "Choose No to change only the category." : "They stay where they are.");

    private static string MonthTitle(YearMonth month) =>
        new DateTime(month.Year, month.Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    /// The words for <paramref name="plan"/>: per month, oldest first, what leaves each category and what reaches it; and each month
    /// left out, oldest first, with its fixed words, or a refused month's (<paramref name="refused"/>).
    /// </summary>
    public async Task<AllocationMovesView> DescribeAsync(E.MovesPlan plan, IReadOnlyList<RefusedMonth> refused, RefusedForm form)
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
            LeftOut = plan.LeftOut.Select(m => new LeftOutMonthView(m.ToString(), LeftOutWords(m)))
                .Concat(refused.Select(r => new LeftOutMonthView(r.Month.ToString(), RefusedWords(r.Month, r.Refusal, form))))
                .OrderBy(l => l.Month, StringComparer.Ordinal).ToList(),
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
/// <see cref="LeftOut"/>, each past month whose moves would change a figure, so whose allocations were left where they were, with fixed words. No months:
/// nothing would move, and the client asks nothing.
/// </summary>
public sealed record AllocationMovesView(IReadOnlyList<MovedMonthView> Months)
{
    public IReadOnlyList<LeftOutMonthView> LeftOut { get; init; } = [];
}

/// <summary>
/// What a pending category change would move (<see cref="CategoryChangeAllocations.PendingAsync"/>): the verified plan, and each past
/// month whose moves the write would refuse, with its words. A refused month is in neither the plan's shifts nor its left-out months.
/// </summary>
public sealed record PendingMoves(E.MovesPlan Plan, IReadOnlyList<RefusedMonth> Refused);

/// <summary>A past month whose moves the write would refuse, and the refusal's words.</summary>
public sealed record RefusedMonth(YearMonth Month, string Refusal);

/// <summary>Which words a refused month gets: the preview's question, or the answer after a Yes.</summary>
public enum RefusedForm { Question, Answer }

/// <summary>One month of moves, written yyyy-MM.</summary>
public sealed record MovedMonthView(string Month, IReadOnlyList<MovedCategoryView> Changes);

/// <summary>A category's allocation change in the month: less than zero is taken from it, more than zero given to it.</summary>
public sealed record MovedCategoryView(Guid CategoryId, string Name, long ChangeCents);

/// <summary>A past month whose moves are left out, written yyyy-MM, and the words that say why.</summary>
public sealed record LeftOutMonthView(string Month, string Words);
