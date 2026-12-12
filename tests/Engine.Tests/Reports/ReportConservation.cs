using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Reports;

namespace Budgeting.Engine.Tests.Reports;

/// <summary>
/// The reports' conservation (spec 4.28): over any range with every account chosen, income less spending equals the change
/// across the range in the summed balances of the Cash and Credit accounts, less the starting-balance and balancing rows on
/// them dated in the range. A balance is the sum of its top-level rows, and a split's lines add up to it, so the change is the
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
        var change = inputs.Entries
            .Where(e => budgetAccounts.Contains(e.Entry.AccountId) && e.Entry.Date >= from && e.Entry.Date <= to)
            .Where(e => !e.Entry.IsStartingBalance && !e.IsBalancing)
            .Aggregate(Money.Zero, (s, e) => s + e.Entry.Amount);

        Assert.True(
            income - spending == change,
            $"From {from} to {to}: income {income} less spending {spending} should equal the change in cash and card balances, " +
            $"less starting-balance and balancing rows, {change}.");
    }
}
