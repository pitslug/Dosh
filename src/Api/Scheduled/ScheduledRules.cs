using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>Small, named rules about needs by a date (bills in code) and pays.</summary>
public static class ScheduledRules
{
    /// <summary>True if any bill (active or not) is on the category. A bill is the category's need.</summary>
    public static Task<bool> HasBillAsync(AppDbContext db, Guid categoryId) =>
        db.Set<ScheduledItem>().AnyAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId);

    /// <summary>
    /// A bill's category is a normal leaf category or a loan's payment category, with no other need: no weekly or
    /// monthly Needed amount and no other bill (SPEC 3: at most one need per category, counting both). Which categories
    /// take a need is the need window's rule (<see cref="OneNeed.RequireCanTakeAsync"/>), with its statuses and codes.
    /// This door refuses a second need where the window's write replaces it.
    /// </summary>
    public static async Task RequireBillCategoryAsync(AppDbContext db, Guid categoryId, Guid billId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId)
            ?? throw ApiProblem.BadInput($"There is no category with id {categoryId}.");
        await OneNeed.RequireCanTakeAsync(db, category, byDate: true);
        if (await db.Set<Budgeting.Api.Categories.Need>().AnyAsync(n => n.CategoryId == categoryId))
            throw ApiProblem.Conflict($"{category.Name} already has a Needed amount. Remove it before adding a need by a date; a category has one need.");
        if (await db.Set<ScheduledItem>().AnyAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId && s.Id != billId))
            throw ApiProblem.Conflict($"{category.Name} already has a need by a date. A category has one need.");
    }

    /// <summary>
    /// The item's first occurrence on or after the later of today and its start date, or null when it is inactive or
    /// has none. The same for a bill and a pay: a date rolls on by itself once it passes, and nothing is ever overdue.
    /// It is the engine's own search (<c>Schedule.NextOnOrAfter</c>, as <c>BillNeed.NextDue</c> uses), so the item list
    /// and the budget can never give two answers.
    /// </summary>
    public static DateOnly? NextDue(ScheduledItem item, DateOnly today) =>
        item.IsActive ? ScheduleMapping.TryToEngine(item)?.NextOnOrAfter(ClipToStart(item, today)) : null;

    /// <summary>
    /// The one rule for which occurrences are still to come (the strip, <c>nextDate</c>, <c>nextDue</c>, the Runway's
    /// pays): every occurrence on or after the later of <paramref name="from"/> and the item's start date, up to
    /// <paramref name="through"/>, where <paramref name="from"/> is never before today. Judged by date only.
    /// </summary>
    public static IEnumerable<DateOnly> StillToCome(ScheduledItem item, DateOnly from, DateOnly through)
    {
        var start = ClipToStart(item, from);
        return start > through ? [] : ScheduleMapping.TryToEngine(item)?.Occurrences(start, through) ?? [];
    }

    /// <summary>
    /// The pay Fund until next pay funds up to (owner, 6 December 2026; SPEC 2.3): the earliest occurrence <b>strictly after</b>
    /// today of any active pay, counting only occurrences on or after the pay's start date; two pays on that day are named by
    /// name (case ignored), then id. Strictly after, because a pay dated today is the pay being shared out: the one rule beside
    /// <see cref="NextDue"/>'s "on or after today" that every other pay reader uses. The soonest pay, never the largest
    /// (<c>weeksToPay</c> keeps the largest). Null with no such pay. Judged by date only; never throws.
    /// </summary>
    public static (ScheduledItem Pay, DateOnly Date)? NextPayAfter(IEnumerable<ScheduledItem> pays, DateOnly today)
    {
        if (today >= DateOnly.MaxValue) return null;
        var tomorrow = today.AddDays(1);
        return pays.Where(p => p.IsActive && p.Kind == ScheduledKind.Pay)
            .Select(p => (Pay: p, Date: NextDue(p, tomorrow)))
            .Where(x => x.Date is not null)
            .Select(x => (x.Pay, Date: x.Date!.Value))
            .OrderBy(x => x.Date).ThenBy(x => x.Pay.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Pay.Id)
            .Select(x => ((ScheduledItem, DateOnly)?)x)
            .FirstOrDefault();
    }

    /// <summary>True if the date is one of the item's occurrences on or after its start date.</summary>
    public static bool IsOccurrence(ScheduledItem item, DateOnly date) =>
        date >= item.StartDate && ScheduleMapping.TryToEngine(item)?.Occurrences(date, date).Any() == true;

    /// <summary>The first day an occurrence counts from in a period: the period start, or the item's start if later.</summary>
    public static DateOnly ClipToStart(ScheduledItem item, DateOnly periodStart) =>
        item.StartDate > periodStart ? item.StartDate : periodStart;
}
