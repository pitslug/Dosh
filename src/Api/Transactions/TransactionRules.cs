using Budgeting.Api.Accounts;

namespace Budgeting.Api.Transactions;

/// <summary>Small, named rules about transactions, kept apart from the code that saves them.</summary>
public static class TransactionRules
{
    /// <summary>
    /// A transaction waiting for approval cannot be cleared (approved) until the budget knows what it is:
    /// it has a category, is income, is a transfer, or is split into categorised lines.
    /// </summary>
    public static bool CanClear(bool needsApproval, Guid? categoryId, bool isIncome, bool isTransfer, bool isSplit) =>
        !needsApproval || categoryId is not null || isIncome || isTransfer || isSplit;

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
            throw ApiProblem.Conflict(because ?? "This transaction is reconciled. Unlock it before changing it.");
    }

    public const string OtherLegReconciled = "The other side of this transfer is reconciled. Unlock it before changing the transfer.";
}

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
