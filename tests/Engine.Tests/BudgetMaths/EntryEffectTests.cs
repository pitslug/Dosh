using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>The effect table of spec 2.4, row by row, first match wins.</summary>
public class EntryEffectTests
{
    [Fact]
    public void A_cash_starting_balance_is_income()
    {
        var month = new Scenario().StartingBalance(Cash, Nov1, 1000).Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(1000), month.Income);
        Assert.Equal(D(1000), month.Unallocated);
    }

    [Fact]
    public void A_cash_starting_balance_is_income_even_with_a_category_and_not_flagged_income()
    {
        var s = new Scenario();
        s.Entries.Add(new LedgerEntry(Nov1, Cash, D(500), Groceries, IsIncome: false, IsStartingBalance: true));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(500), month.Income);
        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
    }

    [Fact]
    public void A_transfer_between_cash_accounts_has_no_effect_even_with_a_category()
    {
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Transfer(Cash, Savings, Nov15, 400, category: Groceries, isIncome: true)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(1000), month.Income);
        Assert.All(month.Categories, c => Assert.Equal(Money.Zero, c.Available));
    }

    [Fact]
    public void A_loan_repayment_from_cash_with_a_category_is_cash_activity_on_that_category()
    {
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 3000)
            .Allocate(Nov, MortgagePayment, 2000)
            .Transfer(Cash, Mortgage, Nov15, 2000, category: MortgagePayment)
            .Run(Nov, Nov).Month(Nov);

        var payment = month.Category(MortgagePayment);
        Assert.Equal(D(-2000), payment.Activity);
        Assert.Equal(Money.Zero, payment.Available);
        Assert.Equal(D(1000), month.Unallocated);
    }

    [Fact]
    public void A_redraw_from_a_loan_flagged_as_income_is_income()
    {
        var month = new Scenario()
            .Transfer(Mortgage, Cash, Nov15, 500, isIncome: true)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(500), month.Income);
        Assert.Equal(D(500), month.Unallocated);
    }

    [Fact]
    public void A_cash_transfer_to_a_loan_with_neither_category_nor_income_lands_in_the_uncategorised_bucket()
    {
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Transfer(Cash, House, Nov15, 300)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-300), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(300), month.Category(BudgetCalculator.UncategorisedId).CashOverspent);
    }

    [Fact]
    public void A_cash_transfer_to_a_card_has_no_effect_on_the_cash_leg()
    {
        // Only the card leg counts: it is payment activity, so the payment category goes negative by exactly
        // the transfer and nothing else moves. If the cash leg also counted, Uncategorised would show -100 too.
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Transfer(Cash, CardA, Nov15, 100, category: Groceries)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
        Assert.Equal(Money.Zero, month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(-100), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Cash_income_that_is_not_a_transfer_is_income_even_with_a_category()
    {
        var s = new Scenario();
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(800), Groceries, IsIncome: true));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(800), month.Income);
        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
    }

    [Fact]
    public void A_categorised_cash_inflow_that_is_not_income_adds_to_the_category()
    {
        var month = new Scenario().Refund(Cash, Nov15, 25, Groceries).Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(25), month.Category(Groceries).Available);
        Assert.Equal(Money.Zero, month.Income);
    }

    [Fact]
    public void Loan_and_tracking_entries_have_no_effect()
    {
        var s = new Scenario().StartingBalance(Cash, Nov1, 100);
        s.Entries.Add(new LedgerEntry(Nov1, Mortgage, D(-400000), MortgagePayment, IsIncome: true, IsStartingBalance: true));
        s.Entries.Add(new LedgerEntry(Nov15, Mortgage, D(-1500), MortgagePayment));
        s.Entries.Add(new LedgerEntry(Nov15, House, D(900000), Groceries, IsIncome: true));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(100), month.Income);
        Assert.All(month.Categories, c => Assert.Equal(Money.Zero, c.Available));
    }

    [Fact]
    public void A_cash_transfer_to_a_tracking_account_with_a_category_is_cash_activity_on_that_category()
    {
        // Money put into an investment, categorised: it is spent from the category, not lost from the budget.
        var month = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, Groceries, 300)
            .Transfer(Cash, House, Nov15, 300, category: Groceries)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-300), month.Category(Groceries).Activity);
        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
        Assert.Equal(Money.Zero, month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(700), month.Unallocated);
    }

    [Fact]
    public void A_sale_from_a_tracking_account_into_cash_flagged_as_income_is_income()
    {
        var month = new Scenario()
            .Transfer(House, Cash, Nov15, 5000, isIncome: true)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(5000), month.Income);
        Assert.Equal(D(5000), month.Unallocated);
        Assert.Equal(Money.Zero, month.Category(BudgetCalculator.UncategorisedId).Available);
    }

    [Fact]
    public void A_categorised_card_starting_balance_is_credit_activity_on_that_category_because_the_category_row_comes_first()
    {
        // The table's "has a category" row is above "starting balance, or no category", and the first match wins. The API
        // never stores a categorised starting balance; this pins what the engine does if one arrives.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000).Allocate(Nov, Groceries, 200);
        s.Entries.Add(new LedgerEntry(Nov1, CardA, D(-200), Groceries, IsStartingBalance: true));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-200), month.Category(Groceries).Activity);
        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
        Assert.Equal(D(200), month.Category(CardAPayment).Available);
        Assert.Equal(D(800), month.Unallocated);
    }

    // Pins a known gap, not a rule: the engine does not check that transfer legs arrive in pairs (TODO.md, the entry on
    // equal and opposite pairs). Whoever adds that check rewrites this test to expect the refusal; it is not deleted.
    [Fact]
    public void A_cash_to_card_transfer_arriving_as_the_cash_leg_alone_has_no_effect_so_the_cash_leaves_the_budget_unnoticed()
    {
        // The engine trusts that transfer legs arrive in equal and opposite pairs; it does not check. Pinned as it is today:
        // no throw, no budget figure moves, and conservation no longer holds (the bank is 100.00 lower than the budget says).
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(-100), TransferAccountId: CardA));
        var inputs = s.Inputs();
        var result = BudgetCalculator.Calculate(inputs, Nov, Nov);
        var month = result.Month(Nov);

        Assert.All(month.Categories, c => Assert.Equal(Money.Zero, c.Available));
        Assert.Equal(D(1000), month.Unallocated);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Conservation.AssertHolds(inputs, result));
    }

    [Fact]
    public void Income_on_a_card_throws()
    {
        var s = new Scenario();
        s.Entries.Add(new LedgerEntry(Nov15, CardA, D(100), IsIncome: true));

        Assert.Throws<ArgumentException>(() => BudgetCalculator.Calculate(s.Inputs(), Nov, Nov));
    }
}
