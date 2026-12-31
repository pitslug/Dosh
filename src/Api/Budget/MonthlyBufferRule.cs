using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Engine.Needs;
using Category = Budgeting.Api.Categories.Category;
using CategoryKind = Budgeting.Api.Categories.CategoryKind;

namespace Budgeting.Api.Budget;

/// <summary>Why a nominated monthly buffer is not in effect (docs/SPEC.md 4.9). Sent as a word.</summary>
public enum BufferNotInEffect
{
    /// <summary>The category, or the category holding it, is hidden.</summary>
    Hidden,

    /// <summary>It holds line items, so it is not a leaf.</summary>
    HasItems,

    /// <summary>It is a card's or loan's payment category.</summary>
    NotNormal,

    /// <summary>It has a stored Needed amount or is named by a need by a date.</summary>
    HasNeed,

    /// <summary>More than one category is flagged, so none is in effect.</summary>
    Several,
}

/// <summary>The flagged category and, when it is not in effect, why.</summary>
public sealed record BufferState(Category Category, BufferNotInEffect? NotInEffect)
{
    public bool InEffect => NotInEffect is null;
}

/// <summary>
/// The one rule for whether the nominated monthly buffer is in effect (docs/SPEC.md 2.2, 4.9): it is a shown leaf (not
/// hidden, its parent not hidden, no line items of its own), Normal, with no stored need and not named by a need by a date;
/// and it is the only flagged category. The budget read, <see cref="BudgetSnapshot.Needs"/> and the write-time refusals
/// all judge by it. The write-time refusals are a courtesy: data that breaks the rule (an import, a race, an older row)
/// simply puts the buffer out of effect, and nothing is synthesised for it.
/// </summary>
public static class MonthlyBufferRule
{
    /// <summary>Nominating a category the rule refuses.</summary>
    public const string NotAllowedCode = "buffer_not_allowed";

    /// <summary>Setting a Needed amount or a need by a date on the buffer.</summary>
    public const string TakesNoNeedCode = "buffer_takes_no_need";

    /// <summary>Adding a line item under the buffer, or moving one there.</summary>
    public const string TakesNoItemsCode = "buffer_takes_no_items";

    /// <summary>Hiding the buffer.</summary>
    public const string StaysShownCode = "buffer_stays_shown";

    /// <summary>
    /// Why one category cannot be the buffer, or null when it can. Every judgement of the rule comes here, from the
    /// snapshot (the read) or from rows loaded for a write.
    /// </summary>
    /// <param name="category">The category.</param>
    /// <param name="parentHidden">Whether the category holding it (when it is a line item) is hidden.</param>
    /// <param name="hasItems">Whether it holds line items.</param>
    /// <param name="hasNeed">Whether it has a stored need or a need by a date (active or not) names it.</param>
    public static BufferNotInEffect? Why(Category category, bool parentHidden, bool hasItems, bool hasNeed) =>
        category.IsHidden || parentHidden ? BufferNotInEffect.Hidden
        : hasItems ? BufferNotInEffect.HasItems
        : category.Kind != CategoryKind.Normal ? BufferNotInEffect.NotNormal
        : hasNeed ? BufferNotInEffect.HasNeed
        : null;

    /// <summary>
    /// The nominated buffer as the snapshot stands, or null when no category is flagged. With several flagged it names
    /// the first in budget order and is not in effect.
    /// </summary>
    public static BufferState? Judge(BudgetSnapshot s)
    {
        var flagged = s.Categories.Where(c => c.IsMonthlyBuffer).ToList();
        if (flagged.Count == 0) return null;
        if (flagged.Count > 1)
        {
            var first = BudgetOrder.All(s).FirstOrDefault(c => c.IsMonthlyBuffer)
                ?? flagged.OrderBy(c => c.Id).First();
            return new BufferState(first, BufferNotInEffect.Several);
        }

        var category = flagged[0];
        var parentHidden = category.ParentId is Guid parentId && s.Categories.FirstOrDefault(c => c.Id == parentId) is { IsHidden: true };
        var hasNeed = s.NeedRows.Any(n => n.CategoryId == category.Id)
            || s.ScheduledItems.Any(i => i.Kind == ScheduledKind.Bill && i.CategoryId == category.Id);
        return new BufferState(category, Why(category, parentHidden, !s.IsLeaf(category.Id), hasNeed));
    }

    /// <summary>
    /// The needs the buffer counts, in budget order: every weekly and fortnightly need of a shown leaf (not hidden, its
    /// parent not hidden) other than the buffer itself and flexible savings, whose amount is a goal.
    /// </summary>
    public static List<(Guid CategoryId, Engine.Needs.Need Need)> Counted(BudgetSnapshot s, IReadOnlyDictionary<Guid, Engine.Needs.Need> needs, Guid bufferId) =>
        BudgetOrder.Leaves(s)
            .Where(l => !l.Hidden && l.Leaf.Id != bufferId && !SavingsRule.IsGoal(l.Leaf.Priority))
            .Select(l => (l.Leaf.Id, Need: needs.GetValueOrDefault(l.Leaf.Id)))
            .Where(x => x.Need is WeeklyNeed or FortnightlyNeed)
            .Select(x => (x.Id, x.Need!))
            .ToList();
}
