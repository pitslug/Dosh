using System.Text.Json.Serialization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Reports;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Assistant;

// What an AI assistant is given (docs/SPEC.md 4.40): records of their own, filled field by field from the services' answers, so
// a field added to a page's answer never reaches an assistant by itself. Null fields are left out of the JSON. Anything that
// names a payee, a note or a pay is filled only when the key includes payees ("payees" below); a field added here says which it is.

public sealed record AssistantNeed(string Kind, long AmountCents, NeedMode? Mode, DateOnly? NextDue);

public sealed record AssistantCategory(
    Guid Id, string Name, bool? Hidden, AssistantNeed? Need, long NeededCents, long AllocatedCents, long ActivityCents, long AvailableCents,
    long UnderfundedCents, BudgetStatus Status, IReadOnlyList<AssistantCategory>? LineItems,
    // What it would be underfunded by were its need not snoozed for the month (docs/SPEC.md 4.47); left out when nothing is snoozed.
    long? SnoozedCents = null);

public sealed record AssistantGroup(
    string Name, long NeededCents, long AllocatedCents, long ActivityCents, long AvailableCents, long UnderfundedCents, IReadOnlyList<AssistantCategory> Categories);

public sealed record AssistantPay(string? Name, long AmountCents, DateOnly? NextDate);

public sealed record AssistantComingUp(string Kind, string? Name, DateOnly Date, long AmountCents, bool? Covered);

public sealed record AssistantFundedAhead(int Weeks, DateOnly Until);

public sealed record AssistantDaysOfCash(long Days, long DailySpendCents, DateOnly FromDate, DateOnly ToDate);

/// <summary>What the month's read says of today, whatever month is asked for: apart from the month's own figures, so neither is taken for the other.</summary>
public sealed record AssistantToday(
    DateOnly Date, AssistantFundedAhead? FundedAhead, AssistantDaysOfCash? DaysOfCash, IReadOnlyList<AssistantPay> Pays, IReadOnlyList<AssistantComingUp> ComingUp);

/// <summary><c>HiddenLeftOut</c>: how many hidden categories and line items the answer leaves out, null when none.</summary>
public sealed record AssistantBudget(
    string Month, long UnallocatedCents, long IncomeCents, long CashOverspentCents, long UncategorisedCents, long UnderfundedCents,
    IReadOnlyList<AssistantGroup> Groups, int? HiddenLeftOut, AssistantToday AsAtToday)
{
    public static AssistantBudget From(BudgetMonthView m, DateOnly today, bool hidden, bool payees) => new(
        m.Month, m.UnallocatedCents, m.IncomeCents, m.CashOverspentCents, m.UncategorisedCents, m.Fund.UnderfundedCents,
        m.Groups.Select(g => new AssistantGroup(g.Name, g.Totals.MonthNeededCents, g.Totals.AllocatedCents, g.Totals.ActivityCents, g.Totals.AvailableCents,
            g.Totals.UnderfundedCents, Shown(g.Categories, hidden))).ToList(),
        !hidden && m.Groups.Sum(g => HiddenIn(g.Categories)) is > 0 and var left ? left : null,
        Today(m, today, payees));

    private static AssistantToday Today(BudgetMonthView m, DateOnly today, bool payees) => new(
        today,
        m.FundedAhead is { } ahead ? new AssistantFundedAhead(ahead.Weeks, ahead.Until) : null,
        m.DaysOfCash is { } cash ? new AssistantDaysOfCash(cash.Days, cash.DailySpendCents, cash.FromDate, cash.ToDate) : null,
        m.Pays.Select(p => new AssistantPay(payees ? p.Name : null, p.AmountCents, p.NextDate)).ToList(),
        // A need by a date is named after its category; a pay has a name of its own, which is the kind held back.
        m.ComingUp.Select(c => c.Kind == ScheduledKind.Pay
            ? new AssistantComingUp("pay", payees ? c.Name : null, c.Date, c.AmountCents, null)
            : new AssistantComingUp("needByDate", c.Name, c.Date, c.AmountCents, c.Covered)).ToList());

    private static List<AssistantCategory> Shown(IEnumerable<BudgetCategoryView> categories, bool hidden) =>
        categories.Where(c => hidden || !c.IsHidden).Select(c => Category(c, hidden)).ToList();

    private static int HiddenIn(IEnumerable<BudgetCategoryView> categories) => categories.Sum(c => c.IsHidden ? 1 : HiddenIn(c.Items));

    private static AssistantCategory Category(BudgetCategoryView c, bool hidden) => new(
        c.Id, c.Name, c.IsHidden ? true : null, Need(c), c.Figures.MonthNeededCents, c.Figures.AllocatedCents, c.Figures.ActivityCents, c.Figures.AvailableCents,
        c.Figures.UnderfundedCents, c.Figures.Status, c.Items.Count == 0 ? null : Shown(c.Items, hidden),
        c.Figures.SnoozedCents > 0 ? c.Figures.SnoozedCents : null);

    private static AssistantNeed? Need(BudgetCategoryView c) => c.Need is not { } need ? null
        : new AssistantNeed(need.Kind switch
        {
            NeedKind.Weekly => "weekly",
            NeedKind.Fortnightly => "fortnightly",
            NeedKind.Monthly => "monthly",
            NeedKind.Bill => "byDate",
            NeedKind.Buffer => "monthlyBuffer",
            _ => "other",
        }, need.AmountCents, need.Mode, c.Bill?.NextDue);
}

public sealed record AssistantLoan(int? RateBasisPoints, long RepaymentCents, LoanFrequency Frequency, DateOnly? NextDue);

public sealed record AssistantAccount(
    Guid Id, string Name, AccountGroup Group, TrackingKind? TrackingKind, long BalanceCents, long ClearedBalanceCents, bool? Closed, int WaitingCount, AssistantLoan? Loan);

public sealed record AssistantAccounts(IReadOnlyList<AssistantAccount> Accounts)
{
    public static AssistantAccounts From(IEnumerable<AccountView> accounts) => new(accounts.Select(a => new AssistantAccount(
        a.Id, a.Name, a.Group, a.TrackingKind, a.BalanceCents, a.ClearedBalanceCents, a.IsClosed ? true : null, a.AttentionCount,
        a.Loan is { } loan ? new AssistantLoan(loan.RateBasisPoints, loan.RepaymentCents, loan.Frequency, loan.NextDue) : null)).ToList());
}

public sealed record AssistantSplit(string? Category, long AmountCents, string? Note);

/// <summary><c>TransferWith</c>: the account at a transfer's other end. <c>Payee</c> and every <c>Note</c> only with payees.</summary>
/// <summary><c>Id</c> and <c>Version</c> only on a row waiting for approval, for a key that may change (docs/SPEC.md 4.42).</summary>
public sealed record AssistantTransaction(
    Guid? Id, int? Version, DateOnly Date, string Account, long AmountCents, string? Payee, string? Category, bool? Income, string? TransferWith, bool? StartingBalance, string? Note,
    TransactionState State, bool? WaitsForApproval, IReadOnlyList<AssistantSplit>? Splits);

/// <summary>Every figure is of the rows the filters match. What waits in the whole budget is <see cref="AssistantAccount"/>'s to say.</summary>
public sealed record AssistantTransactions(
    int TotalCount, long OutCents, long InCents, int? NextOffset, IReadOnlyList<AssistantTransaction> Transactions)
{
    /// <param name="versions">For a key that may change, the version of each row on the page that waits for approval; null otherwise.</param>
    public static AssistantTransactions From(AllAccountsList list, IReadOnlyDictionary<Guid, string> accountNames, bool payees,
        IReadOnlyDictionary<Guid, int>? versions = null) => new(
        list.TotalCount, list.OutCents, list.InCents, list.NextOffset,
        list.Transactions.Select(t => new AssistantTransaction(
            versions?.ContainsKey(t.Id) == true ? t.Id : null, versions?.TryGetValue(t.Id, out var version) == true ? version : null, t.Date, t.AccountName, t.AmountCents, payees ? t.PayeeName : null, t.CategoryName ?? t.TransferCategory?.CategoryName,
            t.IsIncome || t.TransferCategory?.IsIncome == true ? true : null,
            t.TransferAccountId is Guid other ? accountNames.GetValueOrDefault(other) : null, t.IsStartingBalance ? true : null,
            Note(t.Memo, payees), t.State, t.NeedsApproval ? true : null,
            t.Splits.Count == 0 ? null : t.Splits.Select(s => new AssistantSplit(s.CategoryName, s.AmountCents, Note(s.Memo, payees))).ToList())).ToList());

    private static string? Note(string memo, bool payees) => payees && memo.Length > 0 ? memo : null;
}

public sealed record AssistantReportRow(string? Id, string Name, long[] Months, long TotalCents, long? AverageCents, IReadOnlyList<AssistantReportRow>? LineItems);

/// <summary>A section's totals; <c>Rows</c> is left out of income without payees, because its rows are payees.</summary>
public sealed record AssistantReportSection(IReadOnlyList<AssistantReportRow>? Rows, long[] Months, long TotalCents, long? AverageCents);

public sealed record AssistantSpendingGroup(string Name, long[] Months, long TotalCents, long? AverageCents, IReadOnlyList<AssistantReportRow> Categories);

public sealed record AssistantSpendingSection(
    IReadOnlyList<AssistantSpendingGroup> Groups, AssistantReportSection? Uncategorised, long[] Months, long TotalCents, long? AverageCents);

public sealed record AssistantReportMonth(string Month, bool Whole);

public sealed record AssistantProfitAndLoss(
    DateOnly From, DateOnly To, bool? CutToTenYears, IReadOnlyList<AssistantReportMonth> Months, AssistantReportSection Income, AssistantSpendingSection Spending,
    AssistantReportSection Net)
{
    public static AssistantProfitAndLoss Of(ProfitLossReport r, bool payees) => new(
        r.From, r.To, r.Cut ? true : null, r.Months.Select(m => new AssistantReportMonth(m.Month, m.Whole)).ToList(),
        new AssistantReportSection(payees ? r.Income.Rows.Select(i => new AssistantReportRow(i.Key, i.Name, i.Months, i.TotalCents, i.AverageCents, null)).ToList() : null,
            r.Income.Months, r.Income.TotalCents, r.Income.AverageCents),
        new AssistantSpendingSection(
            r.Spending.Groups.Select(g => new AssistantSpendingGroup(g.Name, g.Months, g.TotalCents, g.AverageCents, g.Categories.Select(Row).ToList())).ToList(),
            r.Spending.Uncategorised is { } none ? new AssistantReportSection(null, none.Months, none.TotalCents, none.AverageCents) : null,
            r.Spending.Months, r.Spending.TotalCents, r.Spending.AverageCents),
        new AssistantReportSection(null, r.Net.Months, r.Net.TotalCents, r.Net.AverageCents));

    private static AssistantReportRow Row(SpendingRow c) => new(c.Key, c.Name, c.Months, c.TotalCents, c.AverageCents, c.Items?.Select(Row).ToList());
}

public sealed record AssistantSpendingItem(string Key, string Name, long TotalCents, long ShareBasisPoints);

public sealed record AssistantSpendingMonth(string Month, bool Whole, long Cents);

public sealed record AssistantSpendingFocus(string Name, long? AverageCents, IReadOnlyList<AssistantSpendingMonth> Months);

/// <summary>By category, or by payee only with payees (the argument is refused without them). A focus gives its months, never its transactions.</summary>
public sealed record AssistantSpending(
    DateOnly From, DateOnly To, bool? CutToTenYears, long TotalCents, IReadOnlyList<AssistantSpendingItem> Items, AssistantSpendingFocus? Focus)
{
    public static AssistantSpending Of(SpendingReport r) => new(
        r.From, r.To, r.Cut ? true : null, r.TotalCents, r.Items.Select(i => new AssistantSpendingItem(i.Key, i.Name, i.TotalCents, i.ShareBp)).ToList(),
        r.Focus is { } focus ? new AssistantSpendingFocus(focus.Name, focus.AverageCents, focus.Months.Select(m => new AssistantSpendingMonth(m.Month, m.Whole, m.Cents)).ToList()) : null);
}

public sealed record AssistantNetWorthPoint(string At, long AssetsCents, long DebtsCents, long NetCents);

public sealed record AssistantNetWorthAccount(string Name, AccountGroup Group, ReportSide Side, bool? Closed, long OpeningCents, long[] Months);

public sealed record AssistantNetWorth(
    DateOnly From, DateOnly To, bool? CutToTenYears, AssistantNetWorthPoint Opening, IReadOnlyList<AssistantNetWorthPoint> Months, long ChangeCents,
    IReadOnlyList<AssistantNetWorthAccount> Accounts)
{
    public static AssistantNetWorth Of(NetWorthReport r) => new(
        r.From, r.To, r.Cut ? true : null,
        new AssistantNetWorthPoint(r.Opening.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), r.Opening.AssetsCents, r.Opening.DebtsCents, r.Opening.NetCents),
        r.Months.Select(m => new AssistantNetWorthPoint(m.Month, m.AssetsCents, m.DebtsCents, m.NetCents)).ToList(), r.ChangeCents,
        r.Accounts.Select(a => new AssistantNetWorthAccount(a.Name, a.Group, a.Side, a.IsClosed ? true : null, a.OpeningCents, a.Months)).ToList());
}

public sealed record AssistantBalancePoint(DateOnly Date, long Cents);

public sealed record AssistantBalanceAccount(string Name, AccountGroup Group, IReadOnlyList<AssistantBalancePoint> Points);

public sealed record AssistantBalances(
    DateOnly From, DateOnly To, bool? CutToTenYears, IReadOnlyList<AssistantBalanceAccount> Accounts, IReadOnlyList<AssistantBalancePoint> Combined)
{
    public static AssistantBalances Of(BalancesReport r) => new(
        r.From, r.To, r.Cut ? true : null, r.Accounts.Select(a => new AssistantBalanceAccount(a.Name, a.Group, Points(a.Points))).ToList(), Points(r.Combined.Points));

    private static List<AssistantBalancePoint> Points(IEnumerable<BalancePoint> points) => points.Select(p => new AssistantBalancePoint(p.Date, p.Cents)).ToList();
}
