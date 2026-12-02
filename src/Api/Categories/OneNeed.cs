using System.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>
/// One need per category (docs/SPEC.md 4.9, "A category's need"). A category's need is stored in one of two tables: a
/// <see cref="Need"/> row (weekly, fortnightly or monthly) or a need by a date (a bill row in <c>ScheduledItems</c>). Every
/// writer of either goes through the rules here: which categories take a need, the deterministic choice when several needs
/// by a date are found for one category, and the serialisable transaction that writes them. The database backs it with a
/// unique index on <c>ScheduledItems.CategoryId</c> for bill rows (migration <c>NeedOneWriter</c>).
/// </summary>
public static class OneNeed
{
    /// <summary>A need body that is incomplete or out of bounds.</summary>
    public const string InvalidCode = "need_invalid";

    /// <summary>A need on a category that holds line items.</summary>
    public const string OnParentCode = "need_on_parent";

    /// <summary>A need on a card's payment category.</summary>
    public const string OnCardPaymentCode = "need_on_card_payment";

    /// <summary>A need by a date named by an id that is not the category's stored one, or kept when none is stored.</summary>
    public const string StaleCode = "need_by_date_stale";

    public const string ClashWords = "This change clashed with another change made at the same time. Nothing was saved; try again.";

    /// <summary>
    /// The need by a date kept when several are found for one category: an active one before an inactive one, then the lowest
    /// id in its text form. The migration <c>NeedOneWriter</c> removes the others by the same rule.
    /// </summary>
    public static ScheduledItem? Keep(IEnumerable<ScheduledItem> bills) =>
        bills.OrderByDescending(b => b.IsActive).ThenBy(b => b.Id.ToString(), StringComparer.Ordinal).FirstOrDefault();

    /// <summary>The category's need by a date as stored, read only (the kept one when there are several), or null.</summary>
    public static async Task<ScheduledItem?> BillAsync(AppDbContext db, Guid categoryId) =>
        Keep(await db.Set<ScheduledItem>().AsNoTracking().Where(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId).ToListAsync());

    /// <summary>
    /// The category's need by a date, tracked for a write. Any others found for the category are removed in the unit of
    /// work, so the write leaves one.
    /// </summary>
    public static async Task<ScheduledItem?> BillForWriteAsync(AppDbContext db, Guid categoryId)
    {
        var bills = await db.Set<ScheduledItem>().Where(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId).ToListAsync();
        var kept = Keep(bills);
        db.RemoveRange(bills.Where(b => !ReferenceEquals(b, kept)));
        return kept;
    }

    /// <summary>
    /// Refuses a need of any kind on a category that cannot take one: the nominated monthly buffer (it works out its own),
    /// a card's payment category (it fills itself from spending) and a category holding line items. Each is a 409 with its
    /// code, whichever kind is asked for and whichever door it came through. Removing a need is never refused.
    /// </summary>
    public static async Task RequireCanTakeAsync(AppDbContext db, Category category, bool byDate)
    {
        var what = byDate ? "need by a date" : "Needed amount";
        switch (await WhyCannotTakeAsync(db, category))
        {
            case MonthlyBufferRule.TakesNoNeedCode:
                throw ApiProblem.Conflict($"{category.Name} is nominated as the monthly buffer, so it takes no {what}.", MonthlyBufferRule.TakesNoNeedCode);
            case OnCardPaymentCode:
                throw ApiProblem.Conflict($"{category.Name} is a card's payment category; it fills itself as you spend on the card, so it takes no {what}.", OnCardPaymentCode);
            case OnParentCode:
                throw ApiProblem.Conflict(byDate
                    ? $"{category.Name} holds line items. Choose one of its line items instead."
                    : $"{category.Name} holds line items. Set Needed amounts on its line items instead.", OnParentCode);
        }
    }

    /// <summary>
    /// The <c>code</c> a need of any kind but none would be refused with on this category, or null when it may hold one. The
    /// read reports it (<c>mayHold</c>), so a stored need on a category that may no longer hold one is explained, not saved.
    /// </summary>
    public static async Task<string?> WhyCannotTakeAsync(AppDbContext db, Category category) =>
        category.IsMonthlyBuffer ? MonthlyBufferRule.TakesNoNeedCode
        : category.Kind == CategoryKind.CardPayment ? OnCardPaymentCode
        : await CategoryRules.HasItemsAsync(db, category.Id) ? OnParentCode
        : null;

    /// <summary>
    /// Runs a need write, from its reads to its one save, in one serialisable database transaction, so two writes at once
    /// cannot both pass the one-need check. A clash the database detects (a serialisation failure, or the unique index on
    /// a category's need by a date) is a 409 asking to try again; nothing was saved. Inside a transaction already open, the
    /// work joins it.
    /// </summary>
    public static async Task<T> SerialisableAsync<T>(AppDbContext db, Func<Task<T>> work)
    {
        if (db.Database.CurrentTransaction is not null) return await work();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var result = await work();
            await transaction.CommitAsync();
            return result;
        }
        catch (Exception e) when (BudgetService.IsSerialisationClash(e) || IsUniqueClash(e))
        {
            throw ApiProblem.Conflict(ClashWords);
        }
    }

    /// <summary>The unique indexes that hold one need per category: one need by a date, one <see cref="Need"/> row.</summary>
    public static readonly IReadOnlyList<(string Index, string Columns)> OneNeedIndexes =
        [("IX_ScheduledItems_CategoryId", "ScheduledItems.CategoryId"), ("IX_Needs_CategoryId", "Needs.CategoryId")];

    /// <summary>
    /// True when one of the one-need unique indexes refused the save: two writes at once both gave a category a need. Any
    /// other unique violation is not a clash to try again, so it is not recognised here. Postgres names the index
    /// (SQLSTATE 23505); sqlite names the columns in its message. The whole chain of inner exceptions is searched, since
    /// EF Core and the provider each wrap it.
    /// </summary>
    public static bool IsUniqueClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505" } postgres && OneNeedIndexes.Any(i => i.Index == postgres.ConstraintName)) return true;
            if (e is SqliteException { SqliteExtendedErrorCode: 2067 } sqlite && OneNeedIndexes.Any(i => sqlite.Message.Contains(i.Columns, StringComparison.Ordinal))) return true;
        }
        return false;
    }
}
