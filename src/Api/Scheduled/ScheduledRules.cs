using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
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
    /// A bill's category is a normal leaf category or a loan's payment category, with no other need: no weekly or
    /// monthly Needed amount and no other bill (SPEC 3: at most one need per category, counting both). A card's
    /// payment category fills itself from spending, so it takes no bill.
    /// </summary>
    public static async Task RequireBillCategoryAsync(AppDbContext db, Guid categoryId, Guid billId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId)
            ?? throw ApiProblem.BadInput($"There is no category with id {categoryId}.");
        if (category.Kind == CategoryKind.CardPayment)
            throw ApiProblem.BadInput($"{category.Name} is a card's payment category; it fills itself as you spend on the card, so it takes no bill.");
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
    /// The next occurrence still to settle, as things stand now (SPEC 4.15). A bill: its first unpaid occurrence on or
    /// after its start date, which may be overdue and may be before a paid one (the engine's
    /// <see cref="BillNeed.NextUnpaid"/>). A pay: its first occurrence on or after today that is still to come (R6).
    /// </summary>
    public static DateOnly? NextDue(ScheduledItem item, Settlements settlements, DateOnly today)
    {
        if (!item.IsActive) return null;
        if (item.Kind == ScheduledKind.Bill)
            return new BillNeed(Money.FromCents(item.AmountCents), ScheduleMapping.ToEngine(item), item.StartDate, settlements.SettledNow(item)).NextUnpaid();
        return FirstStillToCome(item, settlements, today);
    }

    /// <summary>A pay's first occurrence on or after today that is still to come: <see cref="Settlements.Unsettled"/> from today.</summary>
    private static DateOnly? FirstStillToCome(ScheduledItem item, Settlements settlements, DateOnly today)
    {
        var schedule = ScheduleMapping.ToEngine(item);
        var from = ClipToStart(item, today);
        for (var next = schedule.NextOnOrAfter(from); next is { } d && d <= DateBounds.Max; next = schedule.NextAfter(d))
            if (!settlements.IsSettled(item.Id, d)) return d;
        return null;
    }

    /// <summary>
    /// True if a link to this date may stand: one of the item's occurrences on or after its start date, or, for a link
    /// already made (<paramref name="keepsEarlier"/>), any date before the start date, kept as history.
    /// </summary>
    public static bool IsLinkableDate(ScheduledItem item, DateOnly date, bool keepsEarlier) =>
        (keepsEarlier && date < item.StartDate) || IsOccurrence(item, date);

    /// <summary>True if the date is one of the item's occurrences on or after its start date.</summary>
    public static bool IsOccurrence(ScheduledItem item, DateOnly date) =>
        date >= item.StartDate && ScheduleMapping.ToEngine(item).Occurrences(date, date).Any();

    /// <summary>The first day an occurrence counts from in a period: the period start, or the item's start if later.</summary>
    public static DateOnly ClipToStart(ScheduledItem item, DateOnly periodStart) =>
        item.StartDate > periodStart ? item.StartDate : periodStart;
}
