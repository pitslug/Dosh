using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

/// <summary>What a row takes from its payee (<see cref="PayeeCategory"/>): a category, or income (Unallocated).</summary>
public readonly record struct PayeeCategoryPick(Guid? CategoryId, bool IsIncome);

/// <summary>
/// The payee's category (docs/SPEC.md 4.12, "The payee's category"): the one rule for what a row with no budget effect of its
/// own takes from its payee, read by a bank feed row arriving (<c>IngestService.AddFedAsync</c>), an HTTP ingest row, and a
/// waiting row a payee rule moves to a payee (<see cref="GiveToMovedAsync"/>). It is the first of the payee's Suggested answers,
/// the register's own list (<see cref="Answers"/>: its used categories in the search's order, then its set category if not
/// among them), that the account takes: a shown leaf category usable on the account (<see cref="CategoryRules.CanBeUsedOn"/>),
/// or income on a cash account. The register's edit row fills in the first Suggested answer it offers, read from the same
/// <c>usedCategories</c> and <c>lastCategoryId</c>, so the two agree. Built for a set of payees with a fixed number of queries.
/// </summary>
public sealed class PayeeCategory
{
    private readonly IReadOnlyDictionary<Guid, List<UsedCategory>> _used;
    private readonly Func<Guid, Category?> _category;
    private readonly IReadOnlySet<Guid> _withItems;

    /// <param name="used">Each payee's used categories (<see cref="PayeeDirectory.UsedCategoriesAsync"/>).</param>
    /// <param name="category">A category of <see cref="CategoryIds"/>, tracked, or null.</param>
    /// <param name="withItems">Which of <see cref="CategoryIds"/> hold line items.</param>
    public PayeeCategory(IReadOnlyDictionary<Guid, List<UsedCategory>> used, Func<Guid, Category?> category, IReadOnlySet<Guid> withItems)
    {
        _used = used;
        _category = category;
        _withItems = withItems;
    }

    /// <summary>The payee's Suggested answers in order (docs/SPEC.md 4.12): its used categories, then its set category if not among them; null is income.</summary>
    public static IReadOnlyList<Guid?> Answers(Payee payee, IReadOnlyDictionary<Guid, List<UsedCategory>> used)
    {
        var answers = (used.GetValueOrDefault(payee.Id) ?? []).Select(u => u.CategoryId).ToList();
        if (payee.LastCategoryId is Guid set && !answers.Contains(set)) answers.Add(set);
        return answers;
    }

    /// <summary>Every category any of <paramref name="payees"/>' answers names: the categories the facts must have loaded.</summary>
    public static IEnumerable<Guid> CategoryIds(IEnumerable<Payee> payees, IReadOnlyDictionary<Guid, List<UsedCategory>> used) =>
        payees.SelectMany(p => Answers(p, used)).OfType<Guid>().Distinct();

    /// <summary>What a plain row on an account of <paramref name="group"/> takes from <paramref name="payee"/>, or null for nothing.</summary>
    public PayeeCategoryPick? For(Payee? payee, AccountGroup group)
    {
        if (payee is null) return null;
        foreach (var answer in Answers(payee, _used))
        {
            if (answer is not Guid id)
            {
                // Income is refused on a card, and no other account's plain row takes it from here.
                if (group == AccountGroup.Cash) return new PayeeCategoryPick(null, true);
                continue;
            }
            if (_category(id) is { IsHidden: false } category && !_withItems.Contains(id) && CategoryRules.CanBeUsedOn(category, group))
                return new PayeeCategoryPick(id, false);
        }
        return null;
    }

    /// <summary>
    /// The facts for <paramref name="payees"/>, in three queries at most (none when no payee is stored): their used categories,
    /// the categories their answers name (tracked, read before the line-item check, as a leaf hold needs) and which hold line items.
    /// </summary>
    public static async Task<PayeeCategory> LoadAsync(AppDbContext db, IReadOnlyCollection<Payee> payees, CancellationToken ct = default)
    {
        var stored = payees.Where(p => db.Entry(p).State != EntityState.Added).ToList();
        var used = await PayeeDirectory.UsedCategoriesAsync(db, stored.Select(p => p.Id).Distinct().ToList(), ct);
        var ids = CategoryIds(stored, used).ToList();
        var withItems = new HashSet<Guid>();
        if (ids.Count > 0)
        {
            await db.Set<Category>().Where(c => ids.Contains(c.Id)).LoadAsync(ct);
            withItems = (await db.Set<Category>().Where(c => c.ParentId != null && ids.Contains(c.ParentId.Value))
                .Select(c => c.ParentId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        }
        return new PayeeCategory(used, id => db.Set<Category>().Local.FindEntry(id)?.Entity, withItems);
    }

    /// <summary>
    /// Gives each row of <paramref name="moved"/> that a payee rule just moved to its payee, and that has no budget effect of its
    /// own (no category, not income, no split lines in <paramref name="lines"/>, not a transfer, starting balance or balancing
    /// row), the payee's category by <see cref="For"/>, as a newly arrived bank row takes it (docs/SPEC.md 4.12, "Payee rules"),
    /// when <see cref="TransactionShape.Check"/> accepts it as an ingest row; a row that has one is left alone. Each category given
    /// is held as a leaf (<see cref="CategoryRules.HoldAsLeaf"/>). Changes the unit of work only; a fixed number of queries
    /// however many rows. Answers how many rows took one.
    /// </summary>
    public static async Task<int> GiveToMovedAsync(AppDbContext db, IReadOnlyCollection<Transaction> moved, ILookup<Guid, Transaction> lines, CancellationToken ct = default)
    {
        var bare = moved.Where(t => t.PayeeId is not null && t.SplitParentId is null && t.CategoryId is null && !t.IsIncome && t.TransferAccountId is null
            && !t.IsStartingBalance && !t.IsBalancing && !lines[t.Id].Any()).ToList();
        if (bare.Count == 0) return 0;
        var payeeIds = bare.Select(t => t.PayeeId!.Value).Distinct().ToList();
        var accountIds = bare.Select(t => t.AccountId).Distinct().ToList();
        var payees = (await db.Set<Payee>().Where(p => payeeIds.Contains(p.Id)).ToListAsync(ct)).ToDictionary(p => p.Id);
        var accounts = (await db.Set<Account>().Where(a => accountIds.Contains(a.Id)).ToListAsync(ct)).ToDictionary(a => a.Id);
        var facts = await LoadAsync(db, [.. payees.Values], ct);
        var shapeAccounts = accounts.ToDictionary(a => a.Key, a => ShapeAccount.From(a.Value));
        var given = 0;
        foreach (var row in bare)
        {
            if (!accounts.TryGetValue(row.AccountId, out var account)
                || facts.For(payees.GetValueOrDefault(row.PayeeId!.Value), account.Group) is not { } pick) continue;
            var categories = new Dictionary<Guid, ShapeCategory>();
            Category? category = null;
            if (pick.CategoryId is Guid id)
            {
                category = facts._category(id)!;
                categories[id] = ShapeCategory.From(category, facts._withItems.Contains(id));
            }
            var draft = new ShapeDraft(row.AccountId, null, row.AmountCents, pick.CategoryId, pick.IsIncome, row.State, null) { OtherLeg = OtherLeg.None };
            if (TransactionShape.Check(draft, ShapeMode.Ingest, shapeAccounts, categories, ShapeExisting.From(row)) is not null) continue;
            if (category is not null) CategoryRules.HoldAsLeaf(db, category);
            row.CategoryId = pick.CategoryId;
            row.IsIncome = pick.IsIncome;
            given++;
        }
        return given;
    }
}
