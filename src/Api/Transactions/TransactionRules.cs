using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Transactions;

/// <summary>Why bulk <c>setCategory</c> leaves a row alone (<see cref="TransactionRules.SkipForBulkCategory"/>).</summary>
public enum BulkCategorySkip { Transfer, StartingBalance, Split }

/// <summary>Small, named rules about transactions, kept apart from the code that saves them.</summary>
public static class TransactionRules
{
    /// <summary>
    /// The one rule for what bulk <c>setCategory</c> leaves alone, whatever the row's state (docs/SPEC.md 4.4): a leg of a whole
    /// transfer, a starting balance or a split (a top-level row with lines, <paramref name="hasLines"/>), judged in that order; null
    /// for a row it reaches. A lone leg (<paramref name="isLone"/>, <see cref="TransferLegs.IsLone"/>) is reached as the plain row
    /// it is (owner, 5 December 2026). The bulk write counts its skips by it and the All accounts read's <c>reconciledCount</c>
    /// counts the reconciled rows it reaches, so the confirm's figure and the write agree.
    /// </summary>
    public static BulkCategorySkip? SkipForBulkCategory(Transaction row, bool hasLines, bool isLone) =>
        row.IsTransfer && !isLone ? BulkCategorySkip.Transfer
        : row.IsStartingBalance ? BulkCategorySkip.StartingBalance
        : hasLines ? BulkCategorySkip.Split
        : null;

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
        f = AsBudgeted(f);
        if (f.MayBeUncategorised) return true;
        if (f.OtherGroup is not AccountGroup otherGroup) return HasCategory(f.CategoryId, f.IsIncome, f.IsSplit, isTransferWithoutBudgetEffect: false);
        if (IsTransferWithoutBudgetEffect(f.Group, otherGroup)) return true;
        return HasCategory(f.CategoryId ?? f.OtherLegCategoryId, f.IsIncome || f.OtherLegIsIncome, f.IsSplit, false);
    }

    /// <summary>
    /// The one rule for "a plain row outside the budget takes no category" (owner, 1 December 2026): a plain row (not a
    /// transfer) on a loan has no budget effect (SPEC 2.4), so it never needs a category, from any caller. A plain row on a
    /// tracking account still does when it is written (the shape check asks for one); only the register's flag lets every
    /// tracking row go (<see cref="TakesNoCategory"/>). The shape check, the importer's planner, the attention count's
    /// narrowing and <see cref="TakesNoCategory"/> ask this; the web client's <c>plainRowTakesNoCategory</c> and the fixtures
    /// mirror it from <c>src/web/src/register/plainRowTakesNoCategory.cases.json</c> (<c>PlainRowTakesNoCategoryTests</c>).
    /// </summary>
    public static bool PlainRowTakesNoCategory(AccountGroup group) => group == AccountGroup.Loan;

    /// <summary>
    /// A row that never needs a category because its account is outside the budget (SPEC 2.4: a row on a loan or
    /// tracking account has no budget effect): anything on a tracking account, and a row on a loan that is not a
    /// transfer. A transfer between a loan and cash still needs one, on its cash leg (owner, 1 December 2026).
    /// </summary>
    public static bool TakesNoCategory(AccountGroup group, AccountGroup? otherGroup) =>
        group == AccountGroup.Tracking || (otherGroup is null && PlainRowTakesNoCategory(group));

    /// <summary>
    /// Whether a stored top-level row waits for a category (<see cref="StoredRowHasCategory"/>). Nothing on a
    /// tracking account does, since a tracking account has no budget, and nor does a plain row on a loan
    /// (<see cref="PlainRowTakesNoCategory"/>). This is the row's own flag (<c>needsCategory</c>): each leg of a transfer between
    /// cash and a loan with no category asks for one. What counts it is <see cref="CountsToCategorise"/>.
    /// </summary>
    public static bool NeedsCategory(StoredCategoryFacts f) => !TakesNoCategory(f.Group, AsBudgeted(f).OtherGroup) && !StoredRowHasCategory(f);

    /// <summary>
    /// The facts as the budget reads the row (owner, 5 December 2026): a lone transfer leg (<see cref="StoredCategoryFacts.IsLoneLeg"/>,
    /// <see cref="TransferLegs.IsLone"/>) is the plain row it is in the budget, so it has no other leg and no other account, and
    /// every rule here judges it as that plain row: a lone cash or card leg with no category needs one, a lone loan leg takes none.
    /// </summary>
    private static StoredCategoryFacts AsBudgeted(StoredCategoryFacts f) =>
        f.IsLoneLeg ? f with { OtherGroup = null, OtherLegCategoryId = null, OtherLegIsIncome = false, OtherAccountClosed = false } : f;

    /// <summary>
    /// The loan leg of a transfer with an open cash account: the transfer is counted on its cash leg, where its category
    /// sits. With the cash account closed (its rows are left out of the lists) the loan leg is counted instead, so the
    /// transfer is still found.
    /// </summary>
    public static bool CountedOnItsCashLeg(StoredCategoryFacts f) =>
        f.Group == AccountGroup.Loan && f.OtherGroup == AccountGroup.Cash && !f.OtherAccountClosed;

    /// <summary>
    /// The one counting rule for what is left to categorise (owner, 3 December 2026): a row that <see cref="NeedsCategory"/>,
    /// except the loan leg of a transfer counted on its cash leg (<see cref="CountedOnItsCashLeg"/>), so an uncategorised
    /// transfer between cash and a loan counts once. Every figure and filter that counts reads it (an account's
    /// <c>attentionCount</c>, the register's banner and its to-do filter, All accounts' <c>toCategoriseCount</c> and its
    /// <c>none</c> filter); the row's flags stay as <see cref="NeedsCategory"/> and <see cref="NeedsAttention"/> say.
    /// </summary>
    public static bool CountsToCategorise(StoredCategoryFacts f) => NeedsCategory(f) && !CountedOnItsCashLeg(f);

    /// <summary>
    /// What counts as waiting for the person (<c>attentionCount</c>, the to-do filters): waiting for approval, or counted to
    /// categorise (<see cref="CountsToCategorise"/>). Never on a tracking account.
    /// </summary>
    public static bool CountsForAttention(bool needsApproval, StoredCategoryFacts f) =>
        f.Group != AccountGroup.Tracking && (needsApproval || CountsToCategorise(f));

    /// <summary>
    /// Whether a stored top-level row waits for the person: it needs approval, or it needs a category
    /// (<see cref="NeedsCategory"/>). Nothing on a tracking account does; a row on a loan does only while it waits
    /// for approval or is the loan leg of a transfer with cash that has no category. The register's flags come from here;
    /// the counts from <see cref="CountsForAttention"/> (SPEC 4.2, 4.4).
    /// </summary>
    public static bool NeedsAttention(bool needsApproval, StoredCategoryFacts f) =>
        f.Group != AccountGroup.Tracking && (needsApproval || NeedsCategory(f));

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
    /// A loan payment: a transfer between a cash account and a loan, either way (a payment into the loan or a redraw out of
    /// it). By hand it always uses the loan's payment category on its cash leg (owner, 4 December 2026; SPEC 4.4).
    /// </summary>
    public static bool IsLoanPayment(AccountGroup leg, AccountGroup otherLeg) =>
        (leg, otherLeg) is (AccountGroup.Cash, AccountGroup.Loan) or (AccountGroup.Loan, AccountGroup.Cash);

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
/// are that leg's category and income flag, and <see cref="OtherAccountClosed"/> whether the other account is closed.
/// <see cref="IsLoneLeg"/>: the row is a transfer leg with no other leg (<see cref="TransferLegs.IsLone"/>), which every rule
/// judges as the plain row it is in the budget.
/// </summary>
public readonly record struct StoredCategoryFacts(
    Guid? CategoryId, bool IsIncome, bool IsSplit, bool MayBeUncategorised, AccountGroup Group, AccountGroup? OtherGroup,
    Guid? OtherLegCategoryId, bool OtherLegIsIncome, bool OtherAccountClosed, bool IsLoneLeg);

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
