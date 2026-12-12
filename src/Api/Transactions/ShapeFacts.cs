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
    /// holds line items is read from the database, so line items must be saved before rows that use their parent, and each
    /// category so judged is held for the coming save (<see cref="CategoryRules.HoldAsLeaf"/>); an import passes
    /// <paramref name="categoriesWithItems"/>, read once for its whole apply, instead.
    /// </summary>
    /// <param name="holdLeaves">A hand write or the ingest endpoint: hold each category judged here, and (unless
    /// <paramref name="holdKinds"/> says otherwise) each account at its kind (<see cref="Account.HoldKind"/>), for the coming save.
    /// Never an importer path, which changes nothing in the unit of work until it writes.</param>
    /// <param name="holdKinds">Whether to hold the accounts; null follows <paramref name="holdLeaves"/>. A bank feed pull passes false:
    /// a linked account's kind cannot change, and an unlink waits on the connection's lock (docs/SPEC.md 4.18, "Pulling").</param>
    public static async Task<ShapeFacts> LoadAsync(AppDbContext db, ShapeDraft draft, IReadOnlySet<Guid>? categoriesWithItems = null, bool holdLeaves = false,
        bool? holdKinds = null)
    {
        var accounts = new Dictionary<Guid, Account>();
        foreach (var id in new[] { draft.AccountId, draft.TransferAccountId }.OfType<Guid>().Distinct())
        {
            if (await db.Set<Account>().FindAsync(id) is not { } account) continue;
            accounts[id] = account;
            // The shape is judged on the account's kind as read here, so the save holds it there: a kind change landing before the
            // save fails it (Account.Group is a concurrency token; the kind change needs an account with no transactions).
            if (holdKinds ?? holdLeaves) Account.HoldKind(db, account);
        }

        var categoryIds = (draft.Splits ?? []).Select(l => l.CategoryId).Prepend(draft.CategoryId).OfType<Guid>().Distinct();
        var categories = new Dictionary<Guid, ShapeCategory>();
        foreach (var id in categoryIds)
        {
            if (await db.Set<Category>().FindAsync(id) is not { } category) continue;
            categories[id] = ShapeCategory.From(category, categoriesWithItems?.Contains(id) ?? await CategoryRules.HasItemsAsync(db, id));
            // The write that follows holds each category judged here as read, so a line item gained before its save fails it
            // (Category.ItemsVersion). The importer does not: its apply is serialisable.
            if (holdLeaves) CategoryRules.HoldAsLeaf(db, category);
        }

        return new ShapeFacts(accounts, accounts.ToDictionary(a => a.Key, a => ShapeAccount.From(a.Value)), categories);
    }

    /// <summary>Checks the draft; throws the refusal as the problem the write paths answer with.</summary>
    public void Require(ShapeDraft draft, ShapeMode mode, ShapeExisting? existing)
    {
        if (TransactionShape.Check(draft, mode, Accounts, Categories, existing) is { } refusal) throw refusal.ToProblem();
    }
}
