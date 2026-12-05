using Budgeting.Api.Data;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budget;

/// <summary>
/// Writes the moves list's rows (<see cref="AllocationChange"/>, owner 3 December 2026). Reached only from
/// <see cref="BudgetService"/>'s allocation writes (the allocations a category change moves included) and from undoing or
/// redoing a step that holds allocations, each immediately
/// before its one <c>SaveChanges</c>, inside its serialisable transaction, so a row lands with its change or not at all.
/// Rows are built from the same diff the undo step is (<see cref="UndoJournal.PendingAllocations"/>), or for undo and redo
/// from the step's own entries reversed; a write that changes nothing adds nothing. Rows are written whether or not an undo
/// step is stored. Each row's <see cref="AllocationChange.Sequence"/> (the list's order; the clock's time is for display only)
/// comes from the database on Postgres, with nothing read; on sqlite it is the next of its category and month. Nothing is logged.
/// </summary>
public sealed class AllocationLog(AppDbContext db, TimeProvider time, UndoJournal journal)
{
    /// <summary>A typed allocation, fund underfunded or fund a period: one row per allocation the coming save changes.</summary>
    public Task WriteForSaveAsync(AllocationChangeKind kind) =>
        WriteAsync(journal.PendingAllocations(), _ => (kind, null));

    /// <summary>
    /// A move: the row of the category money left is <see cref="AllocationChangeKind.MovedOut"/>, naming where it went, and
    /// the other <see cref="AllocationChangeKind.MovedIn"/>, naming where it came from. A null side is Unallocated.
    /// </summary>
    public Task WriteForMoveAsync(Guid? from, Guid? to) =>
        WriteAsync(journal.PendingAllocations(), e => e.CategoryId == from ? (AllocationChangeKind.MovedOut, to) : (AllocationChangeKind.MovedIn, from));

    /// <summary>
    /// Fund underfunded or fund until next pay from a category: each target's row is <paramref name="kind"/>
    /// (<see cref="AllocationChangeKind.FundedUnderfunded"/> or <see cref="AllocationChangeKind.FundedUntilPay"/>), naming the
    /// source, and the source's one row <see cref="AllocationChangeKind.FundedOthers"/>, naming no other category.
    /// </summary>
    public Task WriteForFundFromAsync(Guid source, AllocationChangeKind kind = AllocationChangeKind.FundedUnderfunded) =>
        WriteAsync(journal.PendingAllocations(), e => e.CategoryId == source ? (AllocationChangeKind.FundedOthers, null) : (kind, source));

    /// <summary>
    /// The allocations a category change moves with its spending (owner, 5 December 2026): each row is
    /// <see cref="AllocationChangeKind.MovedWithSpending"/>, naming the one category whose allocation moved the other way in that
    /// month when there is exactly one, otherwise none.
    /// </summary>
    public Task WriteForCategoryChangeAsync()
    {
        var entries = journal.PendingAllocations();
        return WriteAsync(entries, e =>
        {
            var others = entries.Where(o => o.Month == e.Month && o.CategoryId != e.CategoryId && Math.Sign(o.After - o.Before) != Math.Sign(e.After - e.Before))
                .Select(o => o.CategoryId).Distinct().Take(2).ToList();
            return (AllocationChangeKind.MovedWithSpending, others.Count == 1 ? others[0] : null);
        });
    }

    /// <summary>Undoing (the step's entries reversed) or redoing (as they are) an allocation step.</summary>
    public Task WriteForStepAsync(IEnumerable<AllocationEntry> entries, bool undo) =>
        WriteAsync(entries.Select(e => undo ? e with { Before = e.After, After = e.Before } : e).Where(e => e.Before != e.After),
            _ => (undo ? AllocationChangeKind.Undone : AllocationChangeKind.Redone, null));

    private async Task WriteAsync(IEnumerable<AllocationEntry> source, Func<AllocationEntry, (AllocationChangeKind Kind, Guid? Other)> describe)
    {
        var entries = source.ToList();
        if (entries.Count == 0) return;
        var at = time.GetUtcNow().UtcTicks;
        var last = db.Database.IsSqlite() ? await LastSequencesAsync(entries) : null;
        foreach (var e in entries)
        {
            var (kind, other) = describe(e);
            // On Postgres the row is added with no sequence and the database assigns one (an identity column), so nothing of
            // this table is read inside the write's serialisable transaction and writes to other categories cannot clash
            // over it. On sqlite, one more than the last of its category and month.
            long sequence = 0;
            if (last is not null)
            {
                sequence = last.GetValueOrDefault((e.CategoryId, e.Month)) + 1;
                last[(e.CategoryId, e.Month)] = sequence;
            }
            db.Add(new AllocationChange
            {
                Month = e.Month, CategoryId = e.CategoryId, BeforeCents = e.Before, AfterCents = e.After,
                Kind = kind, OtherCategoryId = other, AtTicks = at, Sequence = sequence,
            });
        }
    }

    /// <summary>
    /// sqlite only, which has no sequence for a column that is not the key: the last sequence of each category and month the
    /// write touches. sqlite runs one writer at a time, so this read cannot make two writes clash.
    /// </summary>
    private async Task<Dictionary<(Guid CategoryId, int Month), long>> LastSequencesAsync(List<AllocationEntry> entries)
    {
        var months = entries.Select(e => e.Month).Distinct().ToList();
        var categoryIds = entries.Select(e => e.CategoryId).Distinct().ToList();
        return (await db.Set<AllocationChange>()
                .Where(c => months.Contains(c.Month) && categoryIds.Contains(c.CategoryId))
                .GroupBy(c => new { c.CategoryId, c.Month })
                .Select(g => new { g.Key.CategoryId, g.Key.Month, Last = g.Max(c => c.Sequence) })
                .ToListAsync())
            .ToDictionary(x => (x.CategoryId, x.Month), x => x.Last);
    }
}
