using Budgeting.Api.Data;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budget;

/// <summary>
/// Writes the moves list's rows (<see cref="AllocationChange"/>, owner 3 December 2026). Reached only from
/// <see cref="BudgetService"/>'s four allocation writes and from undoing or redoing an allocation step, each immediately
/// before its one <c>SaveChanges</c>, inside its serialisable transaction, so a row lands with its change or not at all.
/// Rows are built from the same diff the undo step is (<see cref="UndoJournal.PendingAllocations"/>), or for undo and redo
/// from the step's own entries reversed; a write that changes nothing adds nothing. Rows are written whether or not an undo
/// step is stored. Each row takes the next <see cref="AllocationChange.Sequence"/> of its category and month, read once per
/// write inside the transaction (the list's order; the clock's time is for display only). Nothing is logged.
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
    /// Fund underfunded from a category: each target's row is <see cref="AllocationChangeKind.FundedUnderfunded"/>, naming the
    /// source, and the source's one row <see cref="AllocationChangeKind.FundedOthers"/>, naming no other category.
    /// </summary>
    public Task WriteForFundFromAsync(Guid source) =>
        WriteAsync(journal.PendingAllocations(), e => e.CategoryId == source ? (AllocationChangeKind.FundedOthers, null) : (AllocationChangeKind.FundedUnderfunded, source));

    /// <summary>Undoing (the step's entries reversed) or redoing (as they are) an allocation step.</summary>
    public Task WriteForStepAsync(IEnumerable<AllocationEntry> entries, bool undo) =>
        WriteAsync(entries.Select(e => undo ? e with { Before = e.After, After = e.Before } : e).Where(e => e.Before != e.After),
            _ => (undo ? AllocationChangeKind.Undone : AllocationChangeKind.Redone, null));

    private async Task WriteAsync(IEnumerable<AllocationEntry> source, Func<AllocationEntry, (AllocationChangeKind Kind, Guid? Other)> describe)
    {
        var entries = source.ToList();
        if (entries.Count == 0) return;
        var at = time.GetUtcNow().UtcTicks;
        var months = entries.Select(e => e.Month).Distinct().ToList();
        var categoryIds = entries.Select(e => e.CategoryId).Distinct().ToList();
        // The last sequence of each category and month the write touches, read in its serialisable transaction, so two writes
        // to one category and month cannot take the same number (and the unique index would refuse it if they did).
        var last = (await db.Set<AllocationChange>()
                .Where(c => months.Contains(c.Month) && categoryIds.Contains(c.CategoryId))
                .GroupBy(c => new { c.CategoryId, c.Month })
                .Select(g => new { g.Key.CategoryId, g.Key.Month, Last = g.Max(c => c.Sequence) })
                .ToListAsync())
            .ToDictionary(x => (x.CategoryId, x.Month), x => x.Last);
        foreach (var e in entries)
        {
            var (kind, other) = describe(e);
            var sequence = last.GetValueOrDefault((e.CategoryId, e.Month)) + 1;
            last[(e.CategoryId, e.Month)] = sequence;
            db.Add(new AllocationChange
            {
                Month = e.Month, CategoryId = e.CategoryId, BeforeCents = e.Before, AfterCents = e.After,
                Kind = kind, OtherCategoryId = other, AtTicks = at, Sequence = sequence,
            });
        }
    }
}
