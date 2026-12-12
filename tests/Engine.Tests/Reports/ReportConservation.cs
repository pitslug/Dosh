using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Reports;

namespace Budgeting.Engine.Tests.Reports;

/// <summary>
/// The reports' conservation (spec 4.28): over any range with every account chosen, income less spending equals the change
/// across the range in the summed balances of the Cash and Credit accounts, less the starting-balance rows on them dated in the
/// range and the balancing rows the reports leave out (those still with the effect the reconcile gave them: a plain row with no
/// category, income on cash and not elsewhere). A balancing row a person has changed counts like any other row. A balance is the sum of its top-level rows, and a split's lines add up to it, so the change is the
/// sum of the entries on those accounts dated in the range.
///
/// Why it holds for every row of 2.4: a loan or tracking row never moves cash and gives no line; a transfer between cash
/// accounts, between cards, or between cash and a card moves nothing in total and gives no line (the card's payment counts
/// nothing, the spending counted when it was made); a transfer between cash and a loan or tracking account moves cash by its
/// cash leg's amount and that leg gives a line of the same amount (income, or spending of minus it); every other cash or card
/// row gives a line of its own amount, the lone card leg with no category included.
/// </summary>
internal static class ReportConservation
{
    public static void AssertHolds(ReportInputs inputs, DateOnly from, DateOnly to)
    {
        var lines = ReportLines.Build(inputs, from, to, inputs.Accounts.Select(a => a.Id));
        var income = lines.Where(l => l.Kind == ReportLineKind.Income).Aggregate(Money.Zero, (s, l) => s + l.Amount);
        var spending = lines.Where(l => l.Kind == ReportLineKind.Spending).Aggregate(Money.Zero, (s, l) => s + l.Amount);

        var budgetAccounts = inputs.Accounts
            .Where(a => a.Kind is AccountKind.Cash or AccountKind.CreditCard)
            .Select(a => a.Id)
            .ToHashSet();
        var kinds = inputs.Accounts.ToDictionary(a => a.Id, a => a.Kind);
        var lone = TransferPairs.LoneFlags(inputs.Entries.Select(e => e.Entry).ToList());
        bool LeftOut(ReportEntry e, int i) =>
            e.Entry.IsStartingBalance
            || (e.IsBalancing && e.Entry.CategoryId is null && (e.Entry.TransferAccountId is null || lone[i])
                && e.Entry.IsIncome == (kinds[e.Entry.AccountId] == AccountKind.Cash));
        var change = inputs.Entries
            .Select((e, i) => (e, i))
            .Where(x => budgetAccounts.Contains(x.e.Entry.AccountId) && x.e.Entry.Date >= from && x.e.Entry.Date <= to)
            .Where(x => !LeftOut(x.e, x.i))
            .Aggregate(Money.Zero, (s, x) => s + x.e.Entry.Amount);

        Assert.True(
            income - spending == change,
            $"From {from} to {to}: income {income} less spending {spending} should equal the change in cash and card balances, " +
            $"less starting-balance rows and the balancing rows left out, {change}.");
    }
}
