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

    // ---- A transfer arriving as one leg only (owner, 3 December 2026) ----
    // A cash leg whose other leg is missing counts as uncategorised spending (or money in), so the cash does not leave the
    // budget unnoticed and the engine does not throw. Its pair is an entry on the other account, transferring back, on the
    // same date, for the opposite amount. Every case runs through Scenario.Run, which checks conservation.

    [Fact]
    public void A_cash_to_card_transfer_arriving_as_the_cash_leg_alone_counts_as_uncategorised_spending()
    {
        // Until 3 December 2026 this leg had no effect, so the bank was 100.00 lower than the budget said.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(-100), TransferAccountId: CardA));
        var result = s.Run(Nov, Dec);

        var uncategorised = result.Month(Nov).Category(BudgetCalculator.UncategorisedId);
        Assert.Equal(D(-100), uncategorised.Available);
        Assert.Equal(D(100), uncategorised.CashOverspent);
        Assert.Equal(Money.Zero, result.Month(Nov).Category(CardAPayment).Available);
        Assert.Equal(D(900), result.Month(Dec).Unallocated);
    }

    [Fact]
    public void A_cash_to_cash_transfer_arriving_as_one_leg_counts_as_uncategorised_activity_on_that_leg()
    {
        // The leg into Savings arrives alone: 250.00 in with no effect would leave the budget 250.00 short of the bank.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(new LedgerEntry(Nov15, Savings, D(250), TransferAccountId: Cash, CategoryId: Groceries));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(250), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
        Assert.Equal(D(1000), month.Unallocated);
    }

    [Fact]
    public void A_cash_to_loan_transfer_arriving_as_the_cash_leg_alone_keeps_its_own_effect()
    {
        // The cash side of a transfer with a loan already carries the budget effect, so nothing changes when it is alone.
        var categorised = new Scenario().StartingBalance(Cash, Nov1, 3000).Allocate(Nov, MortgagePayment, 2000);
        categorised.Entries.Add(new LedgerEntry(Nov15, Cash, D(-2000), MortgagePayment, Mortgage));
        Assert.Equal(Money.Zero, categorised.Run(Nov, Nov).Month(Nov).Category(MortgagePayment).Available);

        var bare = new Scenario().StartingBalance(Cash, Nov1, 3000);
        bare.Entries.Add(new LedgerEntry(Nov15, Cash, D(-500), TransferAccountId: Mortgage));
        Assert.Equal(D(-500), bare.Run(Nov, Nov).Month(Nov).Category(BudgetCalculator.UncategorisedId).Available);
    }

    [Fact]
    public void A_cash_to_tracking_transfer_arriving_as_the_cash_leg_alone_keeps_its_own_effect()
    {
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(-300), Groceries, House));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(Money.Zero, month.Category(Groceries).Available);
        Assert.Equal(Money.Zero, month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(700), month.Unallocated);
    }

    [Fact]
    public void Of_two_like_transfers_only_the_one_missing_its_other_leg_counts()
    {
        // Two 100.00 payments to the card on the same day, one of whose card legs is missing: one pair has no effect on its
        // cash leg, and the lone cash leg is uncategorised spending.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000).Transfer(Cash, CardA, Nov15, 100);
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(-100), TransferAccountId: CardA));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-100), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(-100), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void A_leg_is_paired_only_with_a_leg_on_the_same_date_for_the_opposite_amount()
    {
        // Cash to cash: a Savings leg on another day, and one for another amount, are not this leg's pair, so all three are
        // lone and count on their own, -100.00 + 100.00 + 90.00 in the Uncategorised bucket, and conservation holds.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(-100), TransferAccountId: Savings));
        s.Entries.Add(new LedgerEntry(new DateOnly(2026, 11, 16), Savings, D(100), TransferAccountId: Cash));
        s.Entries.Add(new LedgerEntry(Nov15, Savings, D(90), TransferAccountId: Cash));
        Assert.Equal(D(90), s.Run(Nov, Nov).Month(Nov).Category(BudgetCalculator.UncategorisedId).Available);

        // Cash to a card, where pairing shows: the cash leg's would-be partners are a card leg on another day and one for
        // another amount. Paired with either, the cash leg would have no effect; unpaired it is uncategorised spending, -100.00.
        // The two card legs are lone card legs, still payment activity (the gap SPEC 2.4 names), so the budget holds 190.00
        // less than the bank and conservation is asserted to fail; Scenario.Run says so.
        var card = new Scenario().StartingBalance(Cash, Nov1, 1000);
        card.Entries.Add(new LedgerEntry(Nov15, Cash, D(-100), TransferAccountId: CardA));
        card.Entries.Add(new LedgerEntry(new DateOnly(2026, 11, 16), CardA, D(100), TransferAccountId: Cash));
        card.Entries.Add(new LedgerEntry(Nov15, CardA, D(90), TransferAccountId: Cash));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => card.Run(Nov, Nov));
        var month = BudgetCalculator.Calculate(card.Inputs(), Nov, Nov).Month(Nov);
        Assert.Equal(D(-100), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(-190), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Income_on_a_card_throws()
    {
        var s = new Scenario();
        s.Entries.Add(new LedgerEntry(Nov15, CardA, D(100), IsIncome: true));

        Assert.Throws<ArgumentException>(() => BudgetCalculator.Calculate(s.Inputs(), Nov, Nov));
    }
}
