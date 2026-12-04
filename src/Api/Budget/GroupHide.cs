using Budgeting.Api.Categories;

namespace Budgeting.Api.Budget;

/// <summary>
/// What hiding a whole group clears out (owner, 4 December 2026; docs/SPEC.md 4.6 "Hide a group"): every shown leaf in it that
/// is not a payment category (a shown top-level category with no line items, and the shown line items of a shown category).
/// The read's group figures (<c>returnOnHideCents</c>, <c>laterAllocatedCents</c>, <c>hasLaterAllocations</c>) and the write
/// (<see cref="BudgetService.HideGroupAsync"/>) both call it, so the question and the write never differ.
/// </summary>
public static class GroupHide
{
    /// <summary>The shown top-level categories of the group, in display order: the ones the hide hides.</summary>
    public static List<Category> Shown(BudgetSnapshot s, Guid groupId) => BudgetOrder.TopLevel(s, groupId).Where(c => !c.IsHidden).ToList();

    /// <summary>The leaves the hide clears out, in display order.</summary>
    public static List<Category> Cleared(BudgetSnapshot s, Guid groupId) =>
        Shown(s, groupId)
            .SelectMany(c => s.IsLeaf(c.Id) ? [c] : BudgetOrder.Items(s, c.Id).Where(i => !i.IsHidden))
            .Where(c => c.Kind == CategoryKind.Normal)
            .ToList();

    /// <summary>
    /// What a hide of the group in the computation's month would return (each cleared leaf's Available above zero), what is
    /// allocated to them in later months (signed), and whether any later month holds an allocation (judged per allocation).
    /// </summary>
    public static (long ReturnCents, long LaterCents, bool HasLater) Figures(BudgetComputation c, Guid groupId)
    {
        var cleared = Cleared(c.Snapshot, groupId);
        return (
            cleared.Sum(l => Math.Max(0, c.Row(l.Id).Available.Cents)),
            cleared.Sum(l => c.LaterAllocated(l.Id).Cents),
            cleared.Any(l => c.HasLaterAllocations(l.Id)));
    }
}
