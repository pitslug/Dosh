using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>
/// Savings (owner, 27 December 2026; docs/SPEC.md 4.46): a category whose priority is <see cref="CategoryPriority.Savings"/> holds
/// money put away. Only an ordinary category can be savings, and its need is an amount each week, fortnight or month that is always
/// set aside, or none. Every writer of a need, a need by a date or a priority asks the one rule here, inside its serialisable
/// transaction, so no category is ever stored as savings with a need it does not take.
/// </summary>
public static class SavingsRule
{
    /// <summary>The refusal of a priority, or of a need by a date from the scheduled items, that would break the rule (409).</summary>
    public const string Code = "savings_need";

    public const string OrdinaryWords = "Only an ordinary category can be savings.";
    public const string ByDateWords = "Savings takes an amount each week, fortnight or month, not an amount by a date.";
    public const string TopUpWords = "Savings is always set aside, never topped up.";

    /// <summary>
    /// The one rule: why a category of this kind may not have this priority with the need it would hold, in words for a person, or
    /// null when it may. <paramref name="mode"/> is a weekly, fortnightly or monthly need's; null for a need by a date
    /// (<paramref name="byDate"/>) or none. Pure.
    /// </summary>
    public static string? Refusal(CategoryPriority priority, CategoryKind kind, bool byDate, NeedMode? mode) =>
        priority != CategoryPriority.Savings ? null
        : kind != CategoryKind.Normal ? OrdinaryWords
        : byDate ? ByDateWords
        : mode is { } held && held != NeedMode.SetAside ? TopUpWords
        : null;

    /// <summary>The mode a weekly, fortnightly or monthly need takes when none is sent.</summary>
    public static NeedMode DefaultMode(CategoryPriority priority) => priority == CategoryPriority.Savings ? NeedMode.SetAside : NeedMode.TopUp;

    /// <summary>
    /// <see cref="Refusal"/> with the need stored now for <paramref name="needOf"/>, as every read shows it
    /// (<see cref="OneNeed.ShownByCategory"/>): the category itself, or the one being merged into it.
    /// </summary>
    public static async Task<string?> RefusalForStoredAsync(AppDbContext db, CategoryPriority priority, CategoryKind kind, Guid needOf)
    {
        if (priority != CategoryPriority.Savings) return null;
        var row = await db.Set<Need>().AsNoTracking().FirstOrDefaultAsync(n => n.CategoryId == needOf);
        if (row is not null && StoredShapes.IsReadable(row)) return Refusal(priority, kind, byDate: false, row.Mode);
        return Refusal(priority, kind, await ScheduledRules.HasBillAsync(db, needOf), mode: null);
    }
}
