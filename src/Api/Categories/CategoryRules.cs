using System.Globalization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>The rules about where money and line items may go in the category tree.</summary>
public static class CategoryRules
{
    /// <summary>
    /// Holds a category a write judged to be a leaf, at the <see cref="Category.ItemsVersion"/> it was read with: the coming
    /// save writes the category with that version as its condition (and as its value, so nothing changes), so a line item it
    /// gained since makes the save fail with nothing saved. Call with the tracked row the leaf check read.
    /// </summary>
    public static void HoldAsLeaf(AppDbContext db, Category category) =>
        db.Entry(category).Property(c => c.ItemsVersion).IsModified = true;

    /// <summary>
    /// Raises <see cref="Category.ItemsVersion"/> on every change to which line items <paramref name="parent"/> holds: one
    /// created under it, moved under it or away from it, or deleted. A write holding it as a leaf then fails whatever it read
    /// about its line items, and two such changes at once write the same row, so one of them fails too. Only
    /// <c>CategoryService</c> calls it. A category made by Name what is there is new, and the category with the history
    /// becomes a line item, so that path raises nothing.
    /// </summary>
    public static void RaiseItemsVersion(Category parent) => parent.ItemsVersion++;

    /// <summary>
    /// Money is allocated and spent only on leaves. Returns the category, or refuses one that is missing or
    /// that holds line items.
    /// </summary>
    public static async Task<Category> RequireLeafAsync(AppDbContext db, Guid categoryId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId)
            ?? throw ApiProblem.BadInput($"There is no category with id {categoryId}.");
        if (await HasItemsAsync(db, categoryId))
            throw ApiProblem.BadInput($"{category.Name} holds line items. Choose one of its line items instead.");
        return category;
    }

    /// <summary>
    /// Card spending is credit activity on a normal category. A payment category on a card row is input the
    /// budget engine refuses (SPEC 2.4), so it is never saved.
    /// </summary>
    public static bool CanBeUsedOn(Category category, AccountGroup accountGroup) =>
        accountGroup != AccountGroup.Credit || category.Kind == CategoryKind.Normal;

    public static void RequireUsableOn(Category category, AccountGroup accountGroup)
    {
        if (!CanBeUsedOn(category, accountGroup))
            throw ApiProblem.BadInput($"{category.Name} is a payment category. Spending on a card must use a normal category.");
    }

    public static Task<bool> HasItemsAsync(AppDbContext db, Guid categoryId) =>
        db.Set<Category>().AnyAsync(c => c.ParentId == categoryId);

    /// <summary>Counts split lines too, since they carry categories.</summary>
    public static Task<bool> HasTransactionsAsync(AppDbContext db, Guid categoryId) =>
        db.Set<Transaction>().AnyAsync(t => t.CategoryId == categoryId);

    public static Task<bool> HasAllocationsAsync(AppDbContext db, Guid categoryId) =>
        db.Set<Allocation>().AnyAsync(a => a.CategoryId == categoryId);

    /// <summary>
    /// The code on the refusal of a line item under a category with history (transactions, allocations, a Needed amount
    /// or a need by a date): the client then asks for a name to hold what is there and sends it as <c>holdExistingAs</c>.
    /// </summary>
    public const string HasHistoryCode = "category_has_history";

    /// <summary>
    /// The code on the refusal of <c>holdExistingAs</c> for a category with no history (gone since the client asked, say):
    /// the client then sends the same request without the field.
    /// </summary>
    public const string NoHistoryCode = "category_has_no_history";

    /// <summary>
    /// A category can take line items only if it is a normal, top-level category with no money and no need
    /// of its own; otherwise the money would be stranded on a category that is no longer a leaf. With
    /// <paramref name="holdExisting"/> (a name for what is there was sent) the history is what makes it possible, so a
    /// category without any is refused, and so is a hidden one; the caller then makes the category a line item under a new
    /// parent (<see cref="CategoryService"/>, docs/SPEC.md 4.9 "Name what is there").
    /// </summary>
    public static async Task RequireCanHoldItemsAsync(AppDbContext db, Category parent, bool holdExisting = false)
    {
        if (parent.ParentId is not null)
            throw ApiProblem.BadInput($"{parent.Name} is already a line item. Categories nest one level only.");
        if (parent.Kind != CategoryKind.Normal)
            throw ApiProblem.Conflict($"{parent.Name} is a payment category, so it cannot hold line items.");
        if (parent.IsMonthlyBuffer)
            throw ApiProblem.Conflict($"{parent.Name} is nominated as the monthly buffer, so it cannot hold line items.", MonthlyBufferRule.TakesNoItemsCode);

        string? history = null;
        if (await HasTransactionsAsync(db, parent.Id) || await HasAllocationsAsync(db, parent.Id))
            history = $"{parent.Name} already has transactions or allocations, so it cannot hold line items.";
        else if (await db.Set<Need>().AnyAsync(n => n.CategoryId == parent.Id))
            history = $"{parent.Name} has a Needed amount. Remove it before adding line items.";
        else if (await ScheduledRules.HasBillAsync(db, parent.Id))
            history = $"{parent.Name} has a need by a date. Move it to another category before adding line items.";

        if (!holdExisting)
        {
            if (history is not null) throw ApiProblem.Conflict(history, HasHistoryCode);
            return;
        }
        if (history is null)
            throw ApiProblem.BadInput($"{parent.Name} has no transactions, allocations or need to hold. Send it without holdExistingAs.", NoHistoryCode);
        if (parent.IsHidden)
            throw ApiProblem.Conflict($"{parent.Name} is hidden. Show it before naming a line item to hold what is there.");
    }
}

/// <summary>
/// The system-owned category every card and loan pays from. It is created with the account and cannot be deleted while
/// the account exists (and accounts with history are never deleted). It may be hidden only while its account is closed
/// and it holds nothing in today's month (owner, 1 December 2026): closing the account hides it, reopening shows it.
/// </summary>
public static class PaymentCategories
{
    /// <summary>The name a new card payments group starts with; the group is found by <see cref="PaymentGroupKind"/>.</summary>
    public const string CardGroupName = "Credit card payments";

    /// <summary>The name a new loan repayments group starts with; the group is found by <see cref="PaymentGroupKind"/>.</summary>
    public const string LoanGroupName = "Loan repayments";

    public static CategoryKind? KindFor(AccountGroup group) => group switch
    {
        AccountGroup.Credit => CategoryKind.CardPayment,
        AccountGroup.Loan => CategoryKind.LoanPayment,
        _ => null,
    };

    /// <summary>
    /// Adds the payment category for a card or loan to the unit of work and links the account to it. Only an import passes
    /// <paramref name="externalId"/>: the source category the owner chose as this payment category. With
    /// <paramref name="hidden"/> (a closed account changed into a card or loan) it starts hidden, as a close would have left
    /// it: a new category holds nothing, so the money rule of <see cref="HideOnCloseAsync"/> is met.
    /// </summary>
    public static async Task CreateForAsync(AppDbContext db, Account account, string? externalId = null, bool hidden = false)
    {
        var kind = KindFor(account.Group) ?? throw new InvalidOperationException($"{account.Group} accounts have no payment category.");
        // Found by its system kind, never by name: the owner may rename the group (docs/SPEC.md 4.9).
        var (groupKind, groupName) = kind == CategoryKind.CardPayment
            ? (PaymentGroupKind.CardPayments, CardGroupName)
            : (PaymentGroupKind.LoanPayments, LoanGroupName);
        var group = db.Set<CategoryGroup>().Local.FirstOrDefault(g => g.SystemKind == groupKind)
            ?? await db.Set<CategoryGroup>().Where(g => g.SystemKind == groupKind).OrderBy(g => g.SortOrder).ThenBy(g => g.Id).FirstOrDefaultAsync();
        if (group is null)
        {
            var nextGroupOrder = await db.Set<CategoryGroup>().MaxAsync(g => (int?)g.SortOrder) ?? -1;
            group = new CategoryGroup { Name = groupName, SortOrder = nextGroupOrder + 1, SystemKind = groupKind };
            db.Add(group);
        }

        // Counts categories added earlier in the unit of work too, so an import adding several cards orders them.
        var nextOrder = Math.Max(
            await db.Set<Category>().Where(c => c.GroupId == group.Id).MaxAsync(c => (int?)c.SortOrder) ?? -1,
            db.Set<Category>().Local.Where(c => c.GroupId == group.Id).Select(c => (int?)c.SortOrder).Max() ?? -1);
        // A loan's repayment is funded first by default (brief 5.6); the owner can lower it.
        var priority = kind == CategoryKind.LoanPayment ? CategoryPriority.Critical : CategoryPriority.Important;
        var category = new Category { GroupId = group.Id, Name = account.Name, Kind = kind, Priority = priority, SortOrder = nextOrder + 1, ExternalId = externalId, IsHidden = hidden };
        db.Add(category);
        account.PaymentCategoryId = category.Id;
    }

    /// <summary>Removes a payment category when its account changes to a group that has none.</summary>
    public static async Task RemoveForAsync(AppDbContext db, Account account)
    {
        if (account.PaymentCategoryId is not Guid id) return;
        if (await CategoryRules.HasTransactionsAsync(db, id) || await CategoryRules.HasAllocationsAsync(db, id))
            throw ApiProblem.Conflict($"The payment category for {account.Name} has money in the budget, so the account's kind cannot change.");
        var category = await db.Set<Category>().FindAsync(id);
        account.PaymentCategoryId = null;
        if (category is not null) db.Remove(category);
    }

    public static Task<bool> HasAccountAsync(AppDbContext db, Guid categoryId) =>
        db.Set<Account>().AnyAsync(a => a.PaymentCategoryId == categoryId);

    /// <summary>
    /// Refuses to hide a payment category while its account is open, or while it holds money (or is overspent) in any month
    /// from today's to the last month with data: a hidden category leaves the budget page, so its money would be out of
    /// sight. A category with no account is ordinary in this respect. The decision rests on the account being closed, so the
    /// account is held for the coming save (written with <see cref="Account.IsClosed"/> as its condition): a reopen landing
    /// before the save makes it fail, and an open account's payment category never ends hidden.
    /// </summary>
    public static async Task RequireCanHideAsync(AppDbContext db, Category category, BudgetSnapshotLoader budget)
    {
        var account = await db.Set<Account>().FirstOrDefaultAsync(a => a.PaymentCategoryId == category.Id);
        if (account is null) return;
        if (!account.IsClosed)
            throw ApiProblem.Conflict($"{category.Name} is the payment category of {account.Name}. Close the account to hide it.");
        db.Entry(account).Property(a => a.IsClosed).IsModified = true;
        var money = await budget.MoneyAheadAsync();
        if (money.FirstHeld(category.Id) is not var (month, cents)) return;
        var when = month == money.CurrentMonth ? "this month" : "in " + month.First.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        throw cents > 0
            ? ApiProblem.Conflict($"{category.Name} has {CentsText.Format(cents)} available {when}. Move it to another category before hiding it.")
            : ApiProblem.Conflict($"{category.Name} is overspent by {CentsText.Format(-cents)} {when}. Cover it before hiding it.");
    }

    /// <summary>
    /// Closing a card or loan hides its payment category, unless it holds money (or is overspent) in any month from today's
    /// to the last month with data, which leaves it shown so the money stays in sight. <paramref name="money"/> is read from
    /// what is saved, at most once however many accounts close. Changes the unit of work only.
    /// </summary>
    public static async Task HideOnCloseAsync(AppDbContext db, Account account, MoneyAheadOnce money)
    {
        if (account.PaymentCategoryId is not Guid id || await db.Set<Category>().FindAsync(id) is not { IsHidden: false } category) return;
        if ((await money.GetAsync()).FirstHeld(id) is not null) return;
        category.IsHidden = true;
    }

    /// <summary>
    /// Reopening a card or loan shows its payment category: an open account's must be in sight. The flag is written even when
    /// it reads as shown, so a hide that lands after this read and before the save is overwritten, not kept. Changes the unit
    /// of work only.
    /// </summary>
    public static async Task ShowOnReopenAsync(AppDbContext db, Account account)
    {
        if (account.PaymentCategoryId is not Guid id || await db.Set<Category>().FindAsync(id) is not { } category) return;
        category.IsHidden = false;
        db.Entry(category).Property(c => c.IsHidden).IsModified = true;
    }
}
