using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Engine.Reports;

namespace Budgeting.Api.Reports;

/// <summary>
/// Days of cash (docs/SPEC.md 4.30): cash held today over what was spent a day on average over at most the last 90 days. It reads
/// today, never the viewed month, and only the rows the budget read already loaded: no query of its own. Cash held comes only from
/// <see cref="AccountBalances.AsAt"/> and spending only from <see cref="ReportLines"/> (Profit and loss's total with every account
/// chosen); nothing here restates either. It changes no other figure.
/// </summary>
public static class DaysOfCash
{
    /// <summary>The most days the average looks back over, today included.</summary>
    public const int WindowDays = 90;

    /// <summary>The fewest days the average needs; with fewer there is no figure.</summary>
    public const int FewestDays = 14;

    public static DaysOfCashView? For(BudgetSnapshot s)
    {
        var to = s.Today;
        if (s.Transactions.Count == 0) return null;
        var earliest = s.Transactions.Min(t => t.Date);
        var from = earliest > to.AddDays(-(WindowDays - 1)) ? earliest : to.AddDays(-(WindowDays - 1));
        var days = to.DayNumber - from.DayNumber + 1;
        if (days < FewestDays) return null;

        long spending;
        try
        {
            var (inputs, _) = ReportLedger.Inputs(s.Accounts, s.Categories, s.Transactions);
            spending = ReportLedger.SpendingCents(ReportLines.Build(inputs, from, to, s.Accounts.Select(a => a.Id)));
        }
        catch (Exception e) when (BudgetComputation.IsStoredDataRefusal(e))
        {
            throw BudgetComputation.CouldNotWorkOut(e);
        }
        if (spending <= 0) return null;
        var daily = Rounding.HalfAwayFromZero(spending, days);
        if (daily == 0) return null;

        // Open Cash and Credit accounts: what a card is owed comes off, a card in credit adds (owner, 15 December 2026).
        var held = s.Accounts.Where(a => !a.IsClosed && a.Group is AccountGroup.Cash or AccountGroup.Credit).ToList();
        var balances = AccountBalances.AsAt.From(held, s.Transactions, []);
        var cash = held.Aggregate(0L, (sum, a) => checked(sum + balances.Cents(a.Id, to)));
        return new DaysOfCashView(cash <= 0 ? 0 : cash / daily, daily, from, to);
    }
}
