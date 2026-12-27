using Budgeting.Api.Accounts;
using Budgeting.Api.Reports;
using Budgeting.Engine.Reports;

namespace Budgeting.Api.Budget;

/// <summary>
/// Days of cash (docs/SPEC.md 4.30): cash held today over what was spent a day on average over at most the last 90 days. It reads
/// today, never the viewed month, and only the rows the budget read already loaded: no query of its own. Cash held comes only from
/// <see cref="AccountBalances.AsAt"/> and spending only from <see cref="ReportLines"/> (Profit and loss's total with every account
/// chosen); nothing here restates either. It changes no other figure, and only the month answer a client gets asks for it
/// (<see cref="BudgetService.MonthAsync"/>), never <see cref="BudgetMonthShaper.Shape"/>, which writes also run.
/// </summary>
public static class DaysOfCash
{
    /// <summary>The most days the average looks back over, today included.</summary>
    public const int WindowDays = 90;

    /// <summary>The fewest days the average needs; with fewer there is no figure.</summary>
    public const int FewestDays = 14;

    /// <param name="s">The read's snapshot.</param>
    /// <param name="lines">Every report line of the budget (<see cref="ReportLedger.EveryLine"/>).</param>
    public static DaysOfCashView? For(BudgetSnapshot s, IReadOnlyList<ReportLine> lines)
    {
        var to = s.Today;
        if (s.Transactions.Count == 0) return null;
        var earliest = s.Transactions.Min(t => t.Date);
        var from = earliest > to.AddDays(-(WindowDays - 1)) ? earliest : to.AddDays(-(WindowDays - 1));
        var days = to.DayNumber - from.DayNumber + 1;
        if (days < FewestDays) return null;

        var held = s.Accounts.Where(a => !a.IsClosed && a.Group is AccountGroup.Cash or AccountGroup.Credit).ToList();
        // The engine's refusal of a stored row and stored amounts that cannot be added up answer the budget read's 409; the read
        // has no other filter for an overflow, so every checked sum of the figure is inside this.
        try
        {
            var spending = ReportLedger.SpendingCents(lines.Where(l => l.Date >= from && l.Date <= to));
            if (spending <= 0) return null;
            var daily = Rounding.HalfAwayFromZero(spending, days);
            if (daily == 0) return null;

            // Open Cash and Credit accounts: what a card is owed comes off, a card in credit adds (owner, 15 December 2026).
            var balances = AccountBalances.AsAt.From(held, s.Transactions, []);
            var cash = held.Aggregate(0L, (sum, a) => checked(sum + balances.Cents(a.Id, to)));
            return new DaysOfCashView(cash <= 0 ? 0 : cash / daily, daily, from, to);
        }
        catch (Exception e) when (BudgetComputation.IsStoredDataRefusal(e))
        {
            throw BudgetComputation.CouldNotWorkOut(e);
        }
    }
}
