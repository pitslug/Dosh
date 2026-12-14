using Budgeting.Api.Accounts;

namespace Budgeting.Api.Reports;

// The answers of the four reports (docs/SPEC.md 4.28). Every answer starts { from, to, accountIds, cut }: the dates the server
// worked out, the accounts it read (in the side panel's order) and whether `all` was cut to the last 10 years. Money is integer
// cents; spending is positive for money out. A row's or item's `key` is a category or payee id, `uncategorised`, `no-payee` or
// `transfer:{accountId}`. An average is the total of the whole-month columns over their number, rounded half away from zero, and
// null when the range holds no whole month.

/// <summary>A calendar month of the range, <c>yyyy-MM</c>; whole when the range covers it from its first day to its last.</summary>
public sealed record ReportMonth(string Month, bool Whole);

/// <summary>A row's figures: one per month column, the total and the whole-month average.</summary>
public sealed record ReportTotals(long[] Months, long TotalCents, long? AverageCents);

public sealed record IncomeRow(string Key, string Name, long[] Months, long TotalCents, long? AverageCents);

public sealed record IncomeSection(IReadOnlyList<IncomeRow> Rows, long[] Months, long TotalCents, long? AverageCents);

/// <summary>A category; <c>Items</c> holds a parent's line items (a parent's figures are their sum), null for a leaf.</summary>
public sealed record SpendingRow(string Key, string Name, long[] Months, long TotalCents, long? AverageCents, IReadOnlyList<SpendingRow>? Items);

public sealed record SpendingGroup(Guid GroupId, string Name, IReadOnlyList<SpendingRow> Categories, long[] Months, long TotalCents, long? AverageCents);

public sealed record UncategorisedRow(string Key, long[] Months, long TotalCents, long? AverageCents);

public sealed record SpendingSection(IReadOnlyList<SpendingGroup> Groups, UncategorisedRow? Uncategorised, long[] Months, long TotalCents, long? AverageCents);

/// <summary><c>GET /reports/profit-loss</c>: income by payee, spending by group and category, and net (income less spending).</summary>
public sealed record ProfitLossReport(
    DateOnly From, DateOnly To, IReadOnlyList<Guid> AccountIds, bool Cut,
    IReadOnlyList<ReportMonth> Months, IncomeSection Income, SpendingSection Spending, ReportTotals Net);

/// <summary>Which section of Net worth an account adds to: Cash and Tracking accounts are assets, Credit and Loan accounts debts.</summary>
public enum ReportSide
{
    Assets,
    Debts,
}

public sealed record NetWorthOpening(DateOnly Date, long AssetsCents, long DebtsCents, long NetCents);

public sealed record NetWorthMonth(string Month, long AssetsCents, long DebtsCents, long NetCents);

/// <summary>An account's balances signed as its section shows them: a debt is a positive amount owed (minus the balance).</summary>
public sealed record NetWorthAccount(Guid AccountId, string Name, AccountGroup Group, bool IsClosed, ReportSide Side, long OpeningCents, long[] Months);

/// <summary>The parts Net worth's table folds: Assets' Cash, Tracking and Closed; Debts' Open and Closed.</summary>
public enum NetWorthPartKind
{
    Cash,
    Tracking,
    Open,
    Closed,
}

/// <summary>
/// A part of one side: its accounts in <c>Accounts</c>' order, and their figures added up as their side shows them, so a side's
/// parts add up to its <c>AssetsCents</c> or <c>DebtsCents</c>.
/// </summary>
public sealed record NetWorthPart(ReportSide Side, NetWorthPartKind Part, IReadOnlyList<Guid> AccountIds, long OpeningCents, long[] Months);

/// <summary>
/// <c>GET /reports/net-worth</c>: balances at the end of the day before <c>from</c> (the opening) and at the end of each month
/// (at <c>to</c> for the last). <c>ChangeCents</c> is the net at the end less the net at the opening. <c>Parts</c> lists, in order,
/// Assets' cash, tracking and closed and Debts' open and closed, each only when it holds an account.
/// </summary>
public sealed record NetWorthReport(
    DateOnly From, DateOnly To, IReadOnlyList<Guid> AccountIds, bool Cut,
    NetWorthOpening Opening, IReadOnlyList<NetWorthMonth> Months, IReadOnlyList<NetWorthAccount> Accounts, IReadOnlyList<NetWorthPart> Parts,
    long ChangeCents);

/// <summary>An item's share of the total of the items above zero, in basis points; 0 at or below zero.</summary>
public sealed record SpendingItem(string Key, string Name, long TotalCents, long ShareBp);

public sealed record FocusMonth(string Month, bool Whole, long Cents);

/// <summary>
/// One spending line of the chosen item: a split line is its own row under its parent's <c>TransactionId</c> (the row a register
/// shows) with its own memo. <c>Cents</c> is spending, positive for money out, so a refund is below zero.
/// </summary>
public sealed record SpendingTransaction(
    Guid TransactionId, Guid AccountId, string AccountName, DateOnly Date, string PayeeName, string CategoryName, string Memo, long Cents);

/// <summary>
/// The chosen item's spending lines: within the column whose month is <c>Month</c>, or every line of the range when it is null.
/// <c>Count</c> and <c>TotalCents</c> cover every line chosen; <c>Rows</c> lists the newest <see cref="ReportService.TransactionsCap"/>.
/// </summary>
public sealed record SpendingTransactions(string? Month, int Count, long TotalCents, IReadOnlyList<SpendingTransaction> Rows);

public sealed record SpendingFocus(string Key, string Name, IReadOnlyList<FocusMonth> Months, long? AverageCents, SpendingTransactions Transactions);

/// <summary>
/// <c>GET /reports/spending</c>: items above zero by total (descending), then the rest; <c>RestCents</c> and <c>RestCount</c> are
/// the items above zero after the 15 largest; <c>Focus</c> is the item named by <c>focus</c>, month by month, or null.
/// </summary>
public sealed record SpendingReport(
    DateOnly From, DateOnly To, IReadOnlyList<Guid> AccountIds, bool Cut,
    IReadOnlyList<SpendingItem> Items, long TotalCents, long RestCents, int RestCount, SpendingFocus? Focus);

public sealed record BalancePoint(DateOnly Date, long Cents);

public sealed record BalanceAccount(Guid AccountId, string Name, AccountGroup Group, IReadOnlyList<BalancePoint> Points);

public sealed record BalanceLine(IReadOnlyList<BalancePoint> Points);

/// <summary>
/// <c>GET /reports/balances</c>: for each account and for their total, the balance at the end of the day before <c>from</c>, a
/// point on every day of the range on which it changes, and a point at <c>to</c>.
/// </summary>
public sealed record BalancesReport(
    DateOnly From, DateOnly To, IReadOnlyList<Guid> AccountIds, bool Cut, IReadOnlyList<BalanceAccount> Accounts, BalanceLine Combined);
