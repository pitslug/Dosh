namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// The kind of account a ledger entry sits on. It decides how the entry affects the budget (spec 2.4).
/// </summary>
public enum AccountKind
{
    /// <summary>Money the household holds: bank, savings, cash. Its balance is budget money.</summary>
    Cash,

    /// <summary>A credit card. Spending on it is budgeted; paying it is funded from its payment category.</summary>
    CreditCard,

    /// <summary>A loan or mortgage. Its balance is debt, not budget money.</summary>
    Loan,

    /// <summary>An asset that is tracked but not budgeted, such as property or super.</summary>
    Tracking,
}

/// <summary>The kind of budget category.</summary>
public enum CategoryKind
{
    /// <summary>An ordinary spending category.</summary>
    Normal,

    /// <summary>The system-owned category that holds money set aside to pay a credit card.</summary>
    CardPayment,

    /// <summary>The system-owned category that funds repayments of a loan.</summary>
    LoanPayment,
}

/// <summary>An account as the budget calculation sees it.</summary>
/// <param name="Id">The account id.</param>
/// <param name="Kind">Cash, credit card, loan or tracking.</param>
/// <param name="PaymentCategoryId">
/// The account's payment category. Required for a credit card (it must be a <see cref="CategoryKind.CardPayment"/>
/// category), optional for a loan (a <see cref="CategoryKind.LoanPayment"/> category), and must be null otherwise.
/// </param>
public sealed record Account(Guid Id, AccountKind Kind, Guid? PaymentCategoryId = null);

/// <summary>A budget category as the calculation sees it.</summary>
/// <param name="Id">The category id. <see cref="Guid.Empty"/> is reserved for the Uncategorised bucket.</param>
/// <param name="Kind">Normal, card payment or loan payment.</param>
/// <param name="IsLeaf">
/// True when the category has no line items under it. Money is only allocated to and spent from leaves;
/// parents are sums computed by <see cref="CategoryRollup"/>.
/// </param>
public sealed record Category(Guid Id, CategoryKind Kind, bool IsLeaf = true);

/// <summary>Money allocated to one leaf category in one month.</summary>
/// <param name="Month">The month the money is allocated in.</param>
/// <param name="CategoryId">The leaf category.</param>
/// <param name="Amount">The amount allocated in that month (may be negative to take money back).</param>
public sealed record Allocation(YearMonth Month, Guid CategoryId, Money Amount);

/// <summary>
/// One line of money on one account. A split transaction arrives as one entry per split line,
/// and each leg of a transfer is its own entry.
/// </summary>
/// <param name="Date">The date of the entry. Its calendar month is the budget month it lands in.</param>
/// <param name="AccountId">The account the money moved on.</param>
/// <param name="Amount">Signed amount; positive is money into the account.</param>
/// <param name="CategoryId">The leaf category, or null if none.</param>
/// <param name="TransferAccountId">For a transfer leg, the account on the other side; otherwise null.</param>
/// <param name="IsIncome">True when the entry is income to be allocated.</param>
/// <param name="IsStartingBalance">True for an account's opening balance entry.</param>
/// <param name="TransferPairId">
/// For a transfer leg, the id its two legs share; null otherwise. A leg is paired only with the one other entry carrying
/// this id that mirrors it (<see cref="TransferPairs"/>); a leg without one is lone.
/// </param>
public sealed record LedgerEntry(
    DateOnly Date,
    Guid AccountId,
    Money Amount,
    Guid? CategoryId = null,
    Guid? TransferAccountId = null,
    bool IsIncome = false,
    bool IsStartingBalance = false,
    Guid? TransferPairId = null);

/// <summary>Everything the budget calculation needs. Order within each list does not matter.</summary>
public sealed record BudgetInputs(
    IReadOnlyList<Account> Accounts,
    IReadOnlyList<Category> Categories,
    IReadOnlyList<Allocation> Allocations,
    IReadOnlyList<LedgerEntry> Entries);
