using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Reports;

/// <summary>
/// One ledger entry as the reports read it (spec 4.28): the entry the budget calculation gets, with the two facts
/// <see cref="LedgerEntry"/> does not carry. A split line is its own entry and carries its parent's payee.
/// </summary>
/// <param name="Entry">The entry exactly as the budget calculation gets it.</param>
/// <param name="PayeeId">The transaction's payee (a split line's is its parent's), or null when it has none.</param>
/// <param name="IsBalancing">True for a reconcile's balancing row (<c>IsBalancing</c>), which counts as neither income nor spending.</param>
public sealed record ReportEntry(LedgerEntry Entry, Guid? PayeeId = null, bool IsBalancing = false);

/// <summary>Everything <see cref="ReportLines"/> needs: the accounts and categories as the budget calculation sees them, and every entry of the budget.</summary>
/// <param name="Accounts">Every account of the budget.</param>
/// <param name="Categories">Every category of the budget.</param>
/// <param name="Entries">
/// Every entry of the budget, whatever the range and the accounts chosen: a transfer leg is judged lone or whole over all of them.
/// Order does not matter; a line names its entry by index in this list (<see cref="ReportLine.EntryIndex"/>).
/// </param>
public sealed record ReportInputs(
    IReadOnlyList<Account> Accounts,
    IReadOnlyList<Category> Categories,
    IReadOnlyList<ReportEntry> Entries);

/// <summary>Whether a line is income or spending.</summary>
public enum ReportLineKind
{
    /// <summary>Income, listed under its payee.</summary>
    Income,

    /// <summary>Spending, listed under its category (and its payee for Spending by payee).</summary>
    Spending,
}

/// <summary>What a line is listed under as a payee.</summary>
public enum ReportPayeeKind
{
    /// <summary>The transaction's own payee; <see cref="ReportPayee.Id"/> is the payee id.</summary>
    Payee,

    /// <summary>A transfer leg with no payee; <see cref="ReportPayee.Id"/> is the other account's id.</summary>
    Transfer,

    /// <summary>Any other line with no payee.</summary>
    NoPayee,
}

/// <summary>A line's payee: a payee, the other account of a transfer leg with none, or no payee.</summary>
public readonly record struct ReportPayee(ReportPayeeKind Kind, Guid Id)
{
    /// <summary>The key no payee is listed under.</summary>
    public const string NoPayeeKey = "no-payee";

    /// <summary>The prefix of a transfer leg's key, followed by the other account's id.</summary>
    public const string TransferKeyPrefix = "transfer:";

    public static ReportPayee Of(Guid payeeId) => new(ReportPayeeKind.Payee, payeeId);

    public static ReportPayee TransferWith(Guid accountId) => new(ReportPayeeKind.Transfer, accountId);

    public static ReportPayee None => new(ReportPayeeKind.NoPayee, Guid.Empty);

    /// <summary>The answer's key (spec 4.28): the payee id, <c>transfer:{accountId}</c> or <c>no-payee</c>.</summary>
    public string Key => Kind switch
    {
        ReportPayeeKind.Payee => Id.ToString("D"),
        ReportPayeeKind.Transfer => TransferKeyPrefix + Id.ToString("D"),
        _ => NoPayeeKey,
    };
}

/// <summary>
/// One line of income or spending (spec 4.28). An entry gives at most one line.
/// </summary>
/// <param name="Kind">Income or spending.</param>
/// <param name="Amount">
/// Income: the entry's amount. Spending: minus the entry's amount, so money out is positive and a refund or a redraw is
/// negative.
/// </param>
/// <param name="Date">The entry's date.</param>
/// <param name="AccountId">The account the entry sits on.</param>
/// <param name="CategoryId">
/// Spending: its category, or <see cref="BudgetCalculator.UncategorisedId"/> for Uncategorised. Income: null (income is
/// listed under its payee only).
/// </param>
/// <param name="Payee">What the line is listed under as a payee.</param>
/// <param name="EntryIndex">
/// The index of the entry in <see cref="ReportInputs.Entries"/> that gave this line: the one way back to the stored row,
/// so the input needs no row id of its own. Names are joined by the keys (category, payee and account ids).
/// </param>
public sealed record ReportLine(
    ReportLineKind Kind,
    Money Amount,
    DateOnly Date,
    Guid AccountId,
    Guid? CategoryId,
    ReportPayee Payee,
    int EntryIndex)
{
    /// <summary>The key Uncategorised is listed under.</summary>
    public const string UncategorisedKey = "uncategorised";

    /// <summary>The answer's category key (spec 4.28): the category id or <c>uncategorised</c>; null for income.</summary>
    public string? CategoryKey => CategoryId switch
    {
        null => null,
        Guid id when id == BudgetCalculator.UncategorisedId => UncategorisedKey,
        Guid id => id.ToString("D"),
    };
}
