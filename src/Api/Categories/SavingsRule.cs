using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>
/// Savings (owner, 27 December 2026; docs/SPEC.md 4.46): a category that holds money put away. Only an ordinary category can be
/// savings, and its need is an amount each week, fortnight or month that is always set aside, or none. Critical or flexible (owner,
/// 1 January 2027): <see cref="CategoryPriority.CriticalSavings"/> must have an amount and is short until it is in;
/// <see cref="CategoryPriority.Savings"/> is flexible, its amount a goal nothing is ever short of (<see cref="IsGoal"/>). Every writer of a need, a need by a date or a priority asks the one rule here, inside its serialisable
/// transaction, so no category is ever stored as savings with a need it does not take.
/// </summary>
public static class SavingsRule
{
    /// <summary>The refusal of a priority, or of a need by a date from the scheduled items, that would break the rule (409).</summary>
    public const string Code = "savings_need";

    public const string OrdinaryWords = "Only an ordinary category can be savings.";
    public const string ByDateWords = "Savings takes an amount each week, fortnight or month, not an amount by a date.";
    public const string TopUpWords = "Savings is always set aside, never topped up.";

    public const string NoAmountWords = "Critical savings needs an amount each week, fortnight or month.";

    /// <summary>Money put away, critical or flexible.</summary>
    public static bool IsSavings(CategoryPriority priority) => priority is CategoryPriority.Savings or CategoryPriority.CriticalSavings;

    /// <summary>
    /// Flexible savings: its amount is a goal. It asks for nothing, falls due on nothing, and is funded only when a person
    /// chooses to fund that category.
    /// </summary>
    public static bool IsGoal(CategoryPriority priority) => priority == CategoryPriority.Savings;

    /// <summary>What savings is without an amount of its own (a new line item, a category that only holds line items): flexible.</summary>
    public static CategoryPriority WithNoAmount(CategoryPriority priority) => IsSavings(priority) ? CategoryPriority.Savings : priority;

    /// <summary>
    /// The one rule: why a category of this kind may not have this priority with the need it would hold, in words for a person, or
    /// null when it may. <paramref name="mode"/> and <paramref name="amountCents"/> are a weekly, fortnightly or monthly need's; null
    /// and 0 for a need by a date (<paramref name="byDate"/>) or none. For critical savings an amount of nothing is none. Pure.
    /// </summary>
    public static string? Refusal(CategoryPriority priority, CategoryKind kind, bool byDate, NeedMode? mode, long amountCents) =>
        !IsSavings(priority) ? null
        : kind != CategoryKind.Normal ? OrdinaryWords
        : byDate ? ByDateWords
        : mode is { } held && held != NeedMode.SetAside ? TopUpWords
        : !IsGoal(priority) && (mode is null || amountCents == 0) ? NoAmountWords
        : null;

    /// <summary>The mode a weekly, fortnightly or monthly need takes when none is sent.</summary>
    public static NeedMode DefaultMode(CategoryPriority priority) => IsSavings(priority) ? NeedMode.SetAside : NeedMode.TopUp;

    /// <summary>
    /// <see cref="Refusal"/> with the need stored now for <paramref name="needOf"/>, as every read shows it
    /// (<see cref="OneNeed.ShownByCategory"/>): the category itself, or the one being merged into it.
    /// </summary>
    public static async Task<string?> RefusalForStoredAsync(AppDbContext db, CategoryPriority priority, CategoryKind kind, Guid needOf)
    {
        if (!IsSavings(priority)) return null;
        var row = await db.Set<Need>().AsNoTracking().FirstOrDefaultAsync(n => n.CategoryId == needOf);
        if (row is not null && StoredShapes.IsReadable(row)) return Refusal(priority, kind, byDate: false, row.Mode, row.AmountCents);
        return Refusal(priority, kind, await ScheduledRules.HasBillAsync(db, needOf), mode: null, amountCents: 0);
    }
}
