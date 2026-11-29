using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// The conservation check: the budget must account for every cent of cash, no more and no less.
///
/// Derivation from spec 2.4. Let S(m) be the signed sum of every category's available (spending categories,
/// payment categories and the Uncategorised bucket), O(m) the month's cash overspending and CO(m) its credit
/// overspending. Carry is max(0, available), so summed carry into m is S(m-1) + O(m-1) + CO(m-1). Moves into
/// payment categories equal card spending less credit overspending, so they cancel the card spending except for
/// CO(m). Telescoping gives S(m) = A(&lt;=m) + cashActivity(&lt;=m) + paymentActivity(&lt;=m) + O(&lt;m) - CO(m).
/// Adding Unallocated(m) + FutureDraw(m) = I(&lt;=m) - A(&lt;=m) - O(&lt;m), and noting that every cash entry is
/// income, cash activity, a cash-to-cash leg (which cancel) or a cash-to-card leg (which equals the card leg's
/// payment activity), yields the two equivalent forms checked here:
///
///   (1) sum of positive available + Unallocated + FutureDraw - cashOverspent(m)  = cash held at the end of m
///   (2) sum of signed available   + Unallocated + FutureDraw                     = cash held - creditOverspent(m)
///
/// Form (1) reads: money set aside in categories, plus money not yet allocated by this month or earlier, equals the
/// cash in the bank, except that this month's cash overspending has already been spent but only comes off
/// Unallocated next month. Form (2) is the spec's "category balances plus Unallocated equal cash less uncovered
/// card debt", where the uncovered card debt is this month's credit overspending (earlier months' credit
/// overspending has already been dropped from the budget by the zero-floor on carry).
///
/// It would not hold if a card could transfer to or from a Loan or Tracking account (the card leg would add payment
/// activity that no cash backs), which is why the engine rejects such a transfer as invalid input.
/// </summary>
internal static class Conservation
{
    public static void AssertHolds(BudgetInputs inputs, BudgetResult result)
    {
        var cashAccounts = inputs.Accounts.Where(a => a.Kind == AccountKind.Cash).Select(a => a.Id).ToHashSet();

        foreach (var month in result.Months)
        {
            var cashHeld = inputs.Entries
                .Where(e => cashAccounts.Contains(e.AccountId) && YearMonth.From(e.Date) <= month.Month)
                .Aggregate(Money.Zero, (sum, e) => sum + e.Amount);

            var positive = month.Categories.Aggregate(Money.Zero, (s, c) => s + c.Available.ClampToZero());
            var signed = month.Categories.Aggregate(Money.Zero, (s, c) => s + c.Available);
            var cashOverspent = month.Categories.Aggregate(Money.Zero, (s, c) => s + c.CashOverspent);
            var creditOverspent = month.Categories.Aggregate(Money.Zero, (s, c) => s + c.CreditOverspent);

            Assert.True(
                positive + month.Unallocated + month.FutureDraw - cashOverspent == cashHeld,
                $"Month {month.Month}: positive available {positive} + unallocated {month.Unallocated} + future draw " +
                $"{month.FutureDraw} - cash overspent {cashOverspent} should equal cash held {cashHeld}.");

            Assert.True(
                signed + month.Unallocated + month.FutureDraw == cashHeld - creditOverspent,
                $"Month {month.Month}: signed available {signed} + unallocated {month.Unallocated} + future draw " +
                $"{month.FutureDraw} should equal cash held {cashHeld} - credit overspent {creditOverspent}.");

            Assert.Equal(cashOverspent, month.CashOverspent);
        }
    }
}
