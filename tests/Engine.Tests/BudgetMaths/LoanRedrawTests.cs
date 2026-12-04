using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// A loan payment always uses the loan's payment category, a redraw (money out of the loan into cash) as well as a payment
/// into it (owner, 4 December 2026; spec 2.4): a redraw is cash activity into that category, so its Available rises by the
/// redraw and Unallocated does not move. Every scenario checks conservation through <see cref="Scenario.Run"/>.
/// </summary>
public class LoanRedrawTests
{
    [Fact]
    public void A_payment_and_a_redraw_in_one_month_leave_the_payment_category_holding_the_redraw()
    {
        // 3,000.00 held; 2,000.00 allocated to the repayment and paid on 1 November; 500.00 redrawn on 15 November.
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 3000)
            .Allocate(Nov, MortgagePayment, 2000)
            .Transfer(Cash, Mortgage, Nov1, 2000, category: MortgagePayment)
            .Transfer(Mortgage, Cash, Nov15, 500, category: MortgagePayment)
            .Run(Nov, Nov).Month(Nov);

        var payment = month.Category(MortgagePayment);
        Assert.Equal(D(-1500), payment.Activity);
        Assert.Equal(D(500), payment.Available);
        Assert.Equal(D(3000), month.Income);
        Assert.Equal(D(1000), month.Unallocated);
    }

    [Fact]
    public void A_redraw_larger_than_the_categorys_available_raises_it_by_the_whole_redraw_and_carries_it()
    {
        // 100.00 allocated and paid, so Available is 0.00 before an 800.00 redraw; December carries the 800.00.
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, MortgagePayment, 100)
            .Transfer(Cash, Mortgage, Nov1, 100, category: MortgagePayment)
            .Transfer(Mortgage, Cash, Nov15, 800, category: MortgagePayment)
            .Allocate(Dec, Groceries, 50)
            .Run(Nov, Dec);

        Assert.Equal(D(800), result.Month(Nov).Category(MortgagePayment).Available);
        Assert.Equal(Money.Zero, result.Month(Nov).Category(MortgagePayment).CashOverspent);
        // 900.00 not allocated in November, less December's 50.00 already allocated (FutureDraw).
        Assert.Equal(D(850), result.Month(Nov).Unallocated);
        Assert.Equal(D(800), result.Month(Dec).Category(MortgagePayment).Carry);
        Assert.Equal(D(800), result.Month(Dec).Category(MortgagePayment).Available);
        Assert.Equal(D(850), result.Month(Dec).Unallocated);
    }

    [Fact]
    public void A_month_with_only_a_redraw_puts_it_in_the_payment_category_and_leaves_unallocated_alone()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Transfer(Mortgage, Cash, Dec10, 300, category: MortgagePayment)
            .Run(Nov, Dec);

        var dec = result.Month(Dec);
        Assert.Equal(D(300), dec.Category(MortgagePayment).Activity);
        Assert.Equal(D(300), dec.Category(MortgagePayment).Available);
        Assert.Equal(Money.Zero, dec.Income);
        Assert.Equal(D(1000), dec.Unallocated);
        Assert.Equal(D(1000), result.Month(Nov).Unallocated);
    }
}
