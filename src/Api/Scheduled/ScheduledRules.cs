using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Engine;
using BillNeed = Budgeting.Engine.Needs.BillNeed;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>Small, named rules about bills and pays.</summary>
public static class ScheduledRules
{
    /// <summary>True if any bill (active or not) is paid from the category. A bill is the category's need.</summary>
    public static Task<bool> HasBillAsync(AppDbContext db, Guid categoryId) =>
        db.Set<ScheduledItem>().AnyAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId);

    /// <summary>
    /// A bill's category is a normal leaf category with no other need: no weekly or monthly Needed amount and no
    /// other bill (SPEC 3: at most one need per category, counting both).
    /// </summary>
    public static async Task RequireBillCategoryAsync(AppDbContext db, Guid categoryId, Guid billId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId)
            ?? throw ApiProblem.BadInput($"There is no category with id {categoryId}.");
        if (category.Kind != CategoryKind.Normal)
            throw ApiProblem.BadInput($"{category.Name} is a payment category. A bill needs a normal category.");
        if (await CategoryRules.HasItemsAsync(db, categoryId))
            throw ApiProblem.BadInput($"{category.Name} holds line items. Choose one of its line items instead.");
        if (await db.Set<Budgeting.Api.Categories.Need>().AnyAsync(n => n.CategoryId == categoryId))
            throw ApiProblem.Conflict($"{category.Name} already has a Needed amount. Remove it before adding a bill; a category has one need.");
        if (await db.Set<ScheduledItem>().AnyAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId && s.Id != billId))
            throw ApiProblem.Conflict($"{category.Name} already has a bill. A category has one need.");
    }

    /// <summary>Pay arrives in a cash account; a bill is paid from a cash account or a card.</summary>
    public static async Task RequireAccountAsync(AppDbContext db, ScheduledKind kind, Guid accountId)
    {
        var account = await db.Set<Account>().FindAsync(accountId)
            ?? throw ApiProblem.BadInput($"There is no account with id {accountId}.");
        var allowed = kind == ScheduledKind.Pay
            ? account.Group == AccountGroup.Cash
            : account.Group is AccountGroup.Cash or AccountGroup.Credit;
        if (!allowed)
            throw ApiProblem.BadInput(kind == ScheduledKind.Pay
                ? $"{account.Name} is not a cash account. Pay arrives in a cash account."
                : $"{account.Name} is not a cash account or a card. A bill is paid from one of those.");
    }

    /// <summary>
    /// The next occurrence still to settle. A bill counts from its paid-through date, so an overdue occurrence is
    /// its next due (the engine's <see cref="BillNeed.NextUnpaid"/>). A pay counts from today.
    /// </summary>
    public static DateOnly? NextDue(ScheduledItem item, Settlements settlements, DateOnly today)
    {
        if (!item.IsActive) return null;
        var schedule = ScheduleMapping.ToEngine(item);
        var paidThrough = settlements.PaidThroughNow(item);
        if (item.Kind == ScheduledKind.Bill)
            return new BillNeed(Money.FromCents(item.AmountCents), schedule, paidThrough).NextUnpaid(YearMonth.From(today));
        var yesterday = today.AddDays(-1);
        return schedule.NextAfter(paidThrough > yesterday ? paidThrough : yesterday);
    }

    /// <summary>True if the date is one of the item's occurrences on or after its start date.</summary>
    public static bool IsOccurrence(ScheduledItem item, DateOnly date) =>
        date >= item.StartDate && ScheduleMapping.ToEngine(item).Occurrences(date, date).Any();

    /// <summary>The first day an occurrence counts from in a period: the period start, or the item's start if later.</summary>
    public static DateOnly ClipToStart(ScheduledItem item, DateOnly periodStart) =>
        item.StartDate > periodStart ? item.StartDate : periodStart;
}
