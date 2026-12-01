using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;

namespace Budgeting.Api.Transactions;

/// <summary>
/// Loads what <see cref="TransactionShape.Check"/> needs for one draft: the accounts and categories it names, through
/// the filtered context, so an id from another budget reads as missing. Ids that are not found are left out, and the
/// check refuses them.
/// </summary>
public sealed record ShapeFacts(
    IReadOnlyDictionary<Guid, Account> AccountRows,
    IReadOnlyDictionary<Guid, ShapeAccount> Accounts,
    IReadOnlyDictionary<Guid, ShapeCategory> Categories)
{
    /// <summary>
    /// Accounts are found with <c>FindAsync</c>, so one added earlier in the unit of work counts. Whether a category
    /// holds line items is read from the database, so line items must be saved before rows that use their parent; an import
    /// passes <paramref name="categoriesWithItems"/>, read once for its whole apply, instead.
    /// </summary>
    public static async Task<ShapeFacts> LoadAsync(AppDbContext db, ShapeDraft draft, IReadOnlySet<Guid>? categoriesWithItems = null)
    {
        var accounts = new Dictionary<Guid, Account>();
        foreach (var id in new[] { draft.AccountId, draft.TransferAccountId }.OfType<Guid>().Distinct())
            if (await db.Set<Account>().FindAsync(id) is { } account) accounts[id] = account;

        var categoryIds = (draft.Splits ?? []).Select(l => l.CategoryId).Prepend(draft.CategoryId).OfType<Guid>().Distinct();
        var categories = new Dictionary<Guid, ShapeCategory>();
        foreach (var id in categoryIds)
            if (await db.Set<Category>().FindAsync(id) is { } category)
                categories[id] = ShapeCategory.From(category, categoriesWithItems?.Contains(id) ?? await CategoryRules.HasItemsAsync(db, id));

        return new ShapeFacts(accounts, accounts.ToDictionary(a => a.Key, a => ShapeAccount.From(a.Value)), categories);
    }

    /// <summary>Checks the draft; throws the refusal as the problem the write paths answer with.</summary>
    public void Require(ShapeDraft draft, ShapeMode mode, ShapeExisting? existing)
    {
        if (TransactionShape.Check(draft, mode, Accounts, Categories, existing) is { } refusal) throw refusal.ToProblem();
    }
}
