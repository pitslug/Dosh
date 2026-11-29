using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>Scenarios where the spec 2.4 rules, applied as written, break conservation. Kept skipped and reported.</summary>
public class ConservationGapTests
{
    private const string CardToLoanGap =
        "Spec 2.4 gap: a card's transfer leg to a Loan or Tracking account is payment activity of minus the amount " +
        "received, so paying 200.00 off the mortgage with CardA puts +200.00 into CardA's payment category while the " +
        "loan leg has no effect and no cash moves. With 1,000.00 cash: positive available 200.00 + Unallocated " +
        "1,000.00 = 1,200.00, but cash held is 1,000.00. Needs an owner decision on what that leg should do.";

    [Fact(Skip = CardToLoanGap)]
    public void Paying_a_loan_with_a_credit_card_conserves_cash()
    {
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Transfer(CardA, Mortgage, Nov15, 200)
            .Run(Nov, Nov) // Run asserts conservation and fails here
            .Month(Nov);

        Assert.Equal(D(1000), month.Unallocated);
    }
}
