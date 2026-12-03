using Budgeting.Api.Data;
using Budgeting.Api.Undo;

namespace Budgeting.Api.Budget;

/// <summary>
/// Writes the moves list's rows (<see cref="AllocationChange"/>, owner 3 December 2026). Reached only from
/// <see cref="BudgetService"/>'s four allocation writes and from undoing or redoing an allocation step, each immediately
/// before its one <c>SaveChanges</c>, inside its serialisable transaction, so a row lands with its change or not at all.
/// Rows are built from the same diff the undo step is (<see cref="UndoJournal.PendingAllocations"/>), or for undo and redo
/// from the step's own entries reversed; a write that changes nothing adds nothing. Rows are written whether or not an undo
/// step is stored. Nothing here reads anything inside the transaction, and nothing is logged.
/// </summary>
public sealed class AllocationLog(AppDbContext db, TimeProvider time, UndoJournal journal)
{
    /// <summary>A typed allocation, fund underfunded or fund a period: one row per allocation the coming save changes.</summary>
    public void WriteForSave(AllocationChangeKind kind) =>
        Write(journal.PendingAllocations(), _ => (kind, null));

    /// <summary>
    /// A move: the row of the category money left is <see cref="AllocationChangeKind.MovedOut"/>, naming where it went, and
    /// the other <see cref="AllocationChangeKind.MovedIn"/>, naming where it came from. A null side is Unallocated.
    /// </summary>
    public void WriteForMove(Guid? from, Guid? to) =>
        Write(journal.PendingAllocations(), e => e.CategoryId == from ? (AllocationChangeKind.MovedOut, to) : (AllocationChangeKind.MovedIn, from));

    /// <summary>
    /// Fund underfunded from a category: each target's row is <see cref="AllocationChangeKind.FundedUnderfunded"/>, naming the
    /// source, and the source's one row <see cref="AllocationChangeKind.FundedOthers"/>, naming no other category.
    /// </summary>
    public void WriteForFundFrom(Guid source) =>
        Write(journal.PendingAllocations(), e => e.CategoryId == source ? (AllocationChangeKind.FundedOthers, null) : (AllocationChangeKind.FundedUnderfunded, source));

    /// <summary>Undoing (the step's entries reversed) or redoing (as they are) an allocation step.</summary>
    public void WriteForStep(IEnumerable<AllocationEntry> entries, bool undo) =>
        Write(entries.Select(e => undo ? e with { Before = e.After, After = e.Before } : e).Where(e => e.Before != e.After),
            _ => (undo ? AllocationChangeKind.Undone : AllocationChangeKind.Redone, null));

    private void Write(IEnumerable<AllocationEntry> entries, Func<AllocationEntry, (AllocationChangeKind Kind, Guid? Other)> describe)
    {
        var at = time.GetUtcNow().UtcTicks;
        foreach (var e in entries)
        {
            var (kind, other) = describe(e);
            db.Add(new AllocationChange
            {
                Month = e.Month, CategoryId = e.CategoryId, BeforeCents = e.Before, AfterCents = e.After,
                Kind = kind, OtherCategoryId = other, AtTicks = at,
            });
        }
    }
}
