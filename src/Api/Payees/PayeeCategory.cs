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
/// the register's own list (<see cref="Answers"/>: its used categories, in the order of the payee's <see cref="CategoryChoice"/>),
/// that the account takes: a shown leaf category usable on the account (<see cref="CategoryRules.CanBeUsedOn"/>),
/// or income on a cash account; a plain row on a loan takes neither (<see cref="TransactionRules.PlainRowTakesNoCategory"/>). Only history counts: a payee with no history gives nothing. The register's edit row fills in
/// the first Suggested answer it offers, read from the same <c>usedCategories</c>, so the two agree. Built for a set of payees with a fixed number of queries.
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

    /// <summary>
    /// What a row stored or about to be stored counts as uses of its payee (<see cref="UsedCategory"/>): its category, income (null),
    /// or each split line's category; nothing for a transfer or a row with none.
    /// </summary>
    public static IReadOnlyList<Guid?> UsesOf(Transaction row, IEnumerable<Transaction> lines)
    {
        if (row.TransferAccountId is not null || row.IsStartingBalance) return [];
        var own = lines.Select(l => l.CategoryId).OfType<Guid>().Select(id => (Guid?)id).ToList();
        if (own.Count > 0) return own;
        return row.CategoryId is Guid id ? [id] : row.IsIncome ? [null] : [];
    }

    /// <summary>The payee's Suggested answers in order (docs/SPEC.md 4.12): its used categories, in the order of its choice; null is income.</summary>
    public static IReadOnlyList<Guid?> Answers(Payee payee, IReadOnlyDictionary<Guid, List<UsedCategory>> used) =>
        (used.GetValueOrDefault(payee.Id) ?? []).Select(u => u.CategoryId).ToList();

    /// <summary>Which of the categories the facts loaded hold line items (an ingest row's shape check reads it, so it asks no query).</summary>
    public IReadOnlySet<Guid> CategoriesWithItems => _withItems;

    /// <summary>
    /// <paramref name="stored"/> (one payee's used categories, in the order of <paramref name="choice"/>) with <paramref name="pending"/>
    /// counted too: uses a write in this unit of work is giving the payee that the database does not hold yet (the edit that made
    /// a rule; docs/SPEC.md 4.12), each one use of its category (null is income), counted as the most recent: for last used they
    /// come first, for most used they win a tie.
    /// </summary>
    internal static List<UsedCategory> WithPending(IReadOnlyList<UsedCategory>? stored, IReadOnlyList<Guid?> pending, CategoryChoice choice)
    {
        var list = (stored ?? []).ToList();
        foreach (var use in pending)
        {
            var at = list.FindIndex(u => u.CategoryId == use);
            if (at >= 0) list[at] = list[at] with { Count = list[at].Count + 1 };
            else list.Add(new UsedCategory(use, 1));
        }
        // A stable sort: for most used the count first; then what the pending write uses (the latest); then the stored order.
        var ordered = list.Select((u, i) => (u, i));
        // An unknown stored choice is most used (CategoryChoices.Effective).
        var sorted = CategoryChoices.Effective(choice) == CategoryChoice.LastUsed ? ordered.OrderBy(x => pending.Contains(x.u.CategoryId) ? 0 : 1)
            : ordered.OrderByDescending(x => x.u.Count).ThenBy(x => pending.Contains(x.u.CategoryId) ? 0 : 1);
        return sorted.ThenBy(x => x.i).Select(x => x.u).ToList();
    }

    /// <summary>Every category any of <paramref name="payees"/>' answers names: the categories the facts must have loaded.</summary>
    public static IEnumerable<Guid> CategoryIds(IEnumerable<Payee> payees, IReadOnlyDictionary<Guid, List<UsedCategory>> used) =>
        payees.SelectMany(p => Answers(p, used)).OfType<Guid>().Distinct();

    /// <summary>What a plain row on an account of <paramref name="group"/> takes from <paramref name="payee"/>, or null for nothing.</summary>
    public PayeeCategoryPick? For(Payee? payee, AccountGroup group)
    {
        // A plain row on a loan takes no category, from its payee either (docs/SPEC.md 4.22).
        if (payee is null || TransactionRules.PlainRowTakesNoCategory(group)) return null;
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
    /// The facts for <paramref name="payees"/>, in three queries at most (none when no payee is stored and nothing is pending): their
    /// used categories (<see cref="WithPending"/>: with <paramref name="pending"/>'s uses for its payee), the categories their answers
    /// name (tracked, read before the line-item check, as a leaf hold needs) and which hold line items.
    /// </summary>
    public static async Task<PayeeCategory> LoadAsync(AppDbContext db, IReadOnlyCollection<Payee> payees, CancellationToken ct = default,
        (Guid PayeeId, IReadOnlyList<Guid?> Uses)? pending = null)
    {
        var stored = payees.Where(p => db.Entry(p).State != EntityState.Added).ToList();
        var used = await PayeeDirectory.UsedCategoriesAsync(db, stored, ct);
        if (pending is { } p0 && p0.Uses.Count > 0 && payees.FirstOrDefault(p => p.Id == p0.PayeeId) is { } pendingPayee)
            used[p0.PayeeId] = WithPending(used.GetValueOrDefault(p0.PayeeId), p0.Uses, pendingPayee.CategoryChoice);
        var ids = CategoryIds(payees, used).ToList();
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
    /// is held as a leaf (<see cref="CategoryRules.HoldAsLeaf"/>). <paramref name="pending"/> is the edit that made the rule: its row's
    /// category, income or lines count as uses of its payee (<see cref="WithPending"/>), so a payee that edit creates or names gives
    /// what the edit gave it. A payee new in the unit of work is read from it. Changes the unit of work only; a fixed number of
    /// queries however many rows. Answers how many rows took one.
    /// </summary>
    public static async Task<int> GiveToMovedAsync(AppDbContext db, IReadOnlyCollection<Transaction> moved, ILookup<Guid, Transaction> lines,
        (Guid PayeeId, IReadOnlyList<Guid?> Uses)? pending = null, CancellationToken ct = default)
    {
        var bare = moved.Where(t => t.PayeeId is not null && t.SplitParentId is null && t.CategoryId is null && !t.IsIncome && t.TransferAccountId is null
            && !t.IsStartingBalance && !t.IsBalancing && !lines[t.Id].Any()).ToList();
        if (bare.Count == 0) return 0;
        var payeeIds = bare.Select(t => t.PayeeId!.Value).Distinct().ToList();
        var accountIds = bare.Select(t => t.AccountId).Distinct().ToList();
        // A payee the edit just created is in the unit of work only.
        var payees = db.Set<Payee>().Local.Where(p => payeeIds.Contains(p.Id) && db.Entry(p).State != EntityState.Deleted).ToDictionary(p => p.Id);
        var unread = payeeIds.Where(id => !payees.ContainsKey(id)).ToList();
        if (unread.Count > 0)
            foreach (var p in await db.Set<Payee>().Where(p => unread.Contains(p.Id)).ToListAsync(ct)) payees[p.Id] = p;
        var accounts = (await db.Set<Account>().Where(a => accountIds.Contains(a.Id)).ToListAsync(ct)).ToDictionary(a => a.Id);
        var facts = await LoadAsync(db, [.. payees.Values], ct, pending);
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
