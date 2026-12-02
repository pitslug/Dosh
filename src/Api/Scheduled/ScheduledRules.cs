using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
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
    /// monthly Needed amount and no other bill (SPEC 3: at most one need per category, counting both). A card's
    /// payment category fills itself from spending, so it takes no need by a date.
    /// </summary>
    public static async Task RequireBillCategoryAsync(AppDbContext db, Guid categoryId, Guid billId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId)
            ?? throw ApiProblem.BadInput($"There is no category with id {categoryId}.");
        if (category.Kind == CategoryKind.CardPayment)
            throw ApiProblem.BadInput($"{category.Name} is a card's payment category; it fills itself as you spend on the card, so it takes no need by a date.");
        if (category.IsMonthlyBuffer)
            throw ApiProblem.Conflict($"{category.Name} is the monthly buffer, which works out its own Needed. It takes no need by a date.", Budget.MonthlyBufferRule.TakesNoNeedCode);
        if (await CategoryRules.HasItemsAsync(db, categoryId))
            throw ApiProblem.BadInput($"{category.Name} holds line items. Choose one of its line items instead.");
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
        item.IsActive ? ScheduleMapping.ToEngine(item).NextOnOrAfter(ClipToStart(item, today)) : null;

    /// <summary>
    /// The one rule for which occurrences are still to come (the strip, <c>nextDate</c>, <c>nextDue</c>, the Runway's
    /// pays): every occurrence on or after the later of <paramref name="from"/> and the item's start date, up to
    /// <paramref name="through"/>, where <paramref name="from"/> is never before today. Judged by date only.
    /// </summary>
    public static IEnumerable<DateOnly> StillToCome(ScheduledItem item, DateOnly from, DateOnly through)
    {
        var start = ClipToStart(item, from);
        return start > through ? [] : ScheduleMapping.ToEngine(item).Occurrences(start, through);
    }

    /// <summary>True if the date is one of the item's occurrences on or after its start date.</summary>
    public static bool IsOccurrence(ScheduledItem item, DateOnly date) =>
        date >= item.StartDate && ScheduleMapping.ToEngine(item).Occurrences(date, date).Any();

    /// <summary>The first day an occurrence counts from in a period: the period start, or the item's start if later.</summary>
    public static DateOnly ClipToStart(ScheduledItem item, DateOnly periodStart) =>
        item.StartDate > periodStart ? item.StartDate : periodStart;
}
