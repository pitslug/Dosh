using Budgeting.Api.Accounts;

namespace Budgeting.Api.Transactions;

/// <summary>Small, named rules about transactions, kept apart from the code that saves them.</summary>
public static class TransactionRules
{
    /// <summary>
    /// SPEC 3, "everything needs a category": a category, the income flag, a split (whose lines each carry one),
    /// or a transfer with no budget effect. A transfer between cash and a loan or tracking account has a budget
    /// effect, so it needs a category or the income flag like anything else. A row outside the budget needs none
    /// at all (<see cref="TakesNoCategory"/>); callers check that first.
    /// </summary>
    public static bool HasCategory(Guid? categoryId, bool isIncome, bool isSplit, bool isTransferWithoutBudgetEffect) =>
        categoryId is not null || isIncome || isSplit || isTransferWithoutBudgetEffect;

    /// <summary>
    /// The system rows that may exist, and be cleared, without a category: starting balances and the balancing row
    /// reconcile adds on a card or loan. (Imported rows may too, but only while uncleared.)
    /// </summary>
    public static bool MayBeUncategorised(Transaction row) => MayBeUncategorised(row.IsStartingBalance, row.IsBalancing);

    public static bool MayBeUncategorised(bool isStartingBalance, bool isBalancing) => isStartingBalance || isBalancing;

    /// <summary>
    /// Whether a stored top-level row has a category in the sense of SPEC 3, or is a system row that may go without.
    /// The one rule for stored rows: it decides whether a row may be cleared and whether it counts towards an
    /// account's <c>attentionCount</c>. A transfer leg counts the category or income its other leg carries, since
    /// the category sits on the cash leg only.
    /// </summary>
    public static bool StoredRowHasCategory(StoredCategoryFacts f)
    {
        if (f.MayBeUncategorised) return true;
        if (f.OtherGroup is not AccountGroup otherGroup) return HasCategory(f.CategoryId, f.IsIncome, f.IsSplit, isTransferWithoutBudgetEffect: false);
        if (IsTransferWithoutBudgetEffect(f.Group, otherGroup)) return true;
        return HasCategory(f.CategoryId ?? f.OtherLegCategoryId, f.IsIncome || f.OtherLegIsIncome, f.IsSplit, false);
    }

    /// <summary>
    /// A row that never needs a category because its account is outside the budget (SPEC 2.4: a row on a loan or
    /// tracking account has no budget effect): anything on a tracking account, and a row on a loan that is not a
    /// transfer. A transfer between a loan and cash still needs one, on its cash leg (owner, 1 December 2026).
    /// </summary>
    public static bool TakesNoCategory(AccountGroup group, AccountGroup? otherGroup) =>
        group == AccountGroup.Tracking || (group == AccountGroup.Loan && otherGroup is null);

    /// <summary>
    /// Whether a stored top-level row waits for a category (<see cref="StoredRowHasCategory"/>). Nothing on a
    /// tracking account does, since a tracking account has no budget, and nor does a plain row on a loan
    /// (<see cref="TakesNoCategory"/>).
    /// </summary>
    public static bool NeedsCategory(StoredCategoryFacts f) => !TakesNoCategory(f.Group, f.OtherGroup) && !StoredRowHasCategory(f);

    /// <summary>
    /// Whether a stored top-level row waits for the person: it needs approval, or it needs a category
    /// (<see cref="NeedsCategory"/>). Nothing on a tracking account does; a row on a loan does only while it waits
    /// for approval or is the loan leg of a transfer with cash that has no category. The register's flags and each
    /// account's <c>attentionCount</c> both come from here (SPEC 4.2, 4.4).
    /// </summary>
    public static bool NeedsAttention(bool needsApproval, StoredCategoryFacts f) =>
        f.Group != AccountGroup.Tracking && (needsApproval || NeedsCategory(f));

    /// <summary>
    /// Whether a stored top-level row counts in the figures of what is left to categorise: an account's
    /// <c>attentionCount</c>, the All accounts banner's <c>toCategoriseCount</c> and the lists it opens (SPEC 4.2, 4.4). A
    /// row that <see cref="NeedsCategory"/>, except the loan leg of a transfer with cash while its cash leg is counted
    /// (<paramref name="cashLegCounted"/>): the category sits on the cash leg, so the transfer counts once there (owner,
    /// 3 December 2026). The row's own flag (<c>needsCategory</c>) is unchanged.
    /// </summary>
    public static bool CountsToCategorise(StoredCategoryFacts f, bool cashLegCounted) =>
        NeedsCategory(f) && !(cashLegCounted && f.Group == AccountGroup.Loan && f.OtherGroup == AccountGroup.Cash);

    /// <summary>
    /// Whether a stored top-level row counts towards what waits for the person: waiting for approval, or counted to
    /// categorise (<see cref="CountsToCategorise"/>). Never on a tracking account.
    /// </summary>
    public static bool CountsForAttention(bool needsApproval, StoredCategoryFacts f, bool cashLegCounted) =>
        f.Group != AccountGroup.Tracking && (needsApproval || CountsToCategorise(f, cashLegCounted));

    /// <summary>True when neither leg of a transfer between these accounts carries a budget effect.</summary>
    public static bool IsTransferWithoutBudgetEffect(AccountGroup leg, AccountGroup otherLeg) =>
        !LegCarriesBudgetEffect(leg, otherLeg) && !LegCarriesBudgetEffect(otherLeg, leg);

    public const string ChooseCategory = "Choose a category for this transaction.";

    /// <summary>
    /// In a transfer, only the cash leg of a transfer with a loan or tracking account carries a budget effect
    /// (a category, or income such as a redraw or a sale). Every other transfer has none (SPEC 2.4).
    /// </summary>
    public static bool LegCarriesBudgetEffect(AccountGroup leg, AccountGroup otherLeg) =>
        leg == AccountGroup.Cash && otherLeg is AccountGroup.Loan or AccountGroup.Tracking;

    /// <summary>
    /// A card may transfer only to or from a cash account or another card. A card-to-loan or card-to-tracking
    /// transfer would add payment money no cash backs, so the budget engine refuses it (SPEC 2.4).
    /// </summary>
    public static bool IsAllowedTransfer(AccountGroup a, AccountGroup b) =>
        !(a == AccountGroup.Credit && b is AccountGroup.Loan or AccountGroup.Tracking)
        && !(b == AccountGroup.Credit && a is AccountGroup.Loan or AccountGroup.Tracking);

    public static void RequireNotReconciled(Transaction row, string? because = null)
    {
        if (row.State == TransactionState.Reconciled)
            throw ApiProblem.Conflict(because ?? ReconciledLock.Refusal);
    }

    public const string OtherLegReconciled = "The other side of this transfer is reconciled. Unlock it before changing the transfer.";
}

/// <summary>
/// What <see cref="TransactionRules.StoredRowHasCategory"/> needs to know about a stored top-level row.
/// <see cref="OtherGroup"/> is the other account's group for a transfer leg, null otherwise; the other-leg fields
/// are that leg's category and income flag.
/// </summary>
public readonly record struct StoredCategoryFacts(
    Guid? CategoryId, bool IsIncome, bool IsSplit, bool MayBeUncategorised, AccountGroup Group, AccountGroup? OtherGroup,
    Guid? OtherLegCategoryId, bool OtherLegIsIncome);

/// <summary>The register's default order and its running total (brief 5.2, SPEC 4.4).</summary>
public static class RegisterOrder
{
    /// <summary>Uncleared rows first, then cleared and reconciled rows; newest first within each.</summary>
    public static List<Transaction> Sort(IEnumerable<Transaction> rows) =>
        rows.OrderBy(t => t.State == TransactionState.Uncleared ? 0 : 1)
            .ThenByDescending(t => t.Date)
            .ThenByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .ToList();

    /// <summary>
    /// The balance after each row, following the displayed order from the bottom up. So the top settled row
    /// shows the cleared balance and the top row the account balance. Split lines must not be passed in.
    /// </summary>
    public static long[] RunningBalances(IReadOnlyList<Transaction> ordered)
    {
        var balances = new long[ordered.Count];
        long total = 0;
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            total += ordered[i].AmountCents;
            balances[i] = total;
        }
        return balances;
    }
}
