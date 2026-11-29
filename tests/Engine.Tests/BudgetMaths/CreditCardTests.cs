using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>The credit card model of spec 2.4 steps 3 and 4 (brief 5.5).</summary>
public class CreditCardTests
{
    private static Scenario WithCash(long dollars = 1000) => new Scenario().StartingBalance(Cash, Nov1, dollars);

    [Fact]
    public void Funded_card_spending_moves_the_money_to_the_payment_category()
    {
        var month = WithCash().Allocate(Nov, Groceries, 100).Spend(CardA, Nov15, 60, Groceries).Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(40), month.Category(Groceries).Available);
        Assert.Equal(D(60), month.Category(Groceries).MovedToPayments);
        Assert.Equal(D(60), month.Category(CardAPayment).Available);
        Assert.Equal(D(60), month.Category(CardAPayment).MovedFromCategories);
        Assert.Equal(Money.Zero, month.Category(Groceries).CreditOverspent);
    }

    [Fact]
    public void Unfunded_card_spending_moves_nothing_and_becomes_credit_overspending()
    {
        var month = WithCash().Spend(CardA, Nov15, 60, Groceries).Run(Nov, Nov).Month(Nov);

        var groceries = month.Category(Groceries);
        Assert.Equal(D(-60), groceries.Available);
        Assert.Equal(D(60), groceries.CreditOverspent);
        Assert.Equal(Money.Zero, groceries.CashOverspent);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Partly_funded_card_spending_moves_the_funded_part_and_the_rest_is_credit_overspending()
    {
        var month = WithCash().Allocate(Nov, Groceries, 40).Spend(CardA, Nov15, 100, Groceries).Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-60), month.Category(Groceries).Available);
        Assert.Equal(D(60), month.Category(Groceries).CreditOverspent);
        Assert.Equal(D(40), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Hand_worked_a_cash_and_card_spending_overspend_the_card_part_first()
    {
        // Allocated 100.00, cash spend 30.00, card spend 120.00.
        var month = WithCash()
            .Allocate(Nov, Groceries, 100)
            .Spend(Cash, Nov15, 30, Groceries)
            .Spend(CardA, Nov15, 120, Groceries)
            .Run(Nov, Nov).Month(Nov);

        var groceries = month.Category(Groceries);
        Assert.Equal(D(-50), groceries.Available);
        Assert.Equal(D(50), groceries.CreditOverspent);
        Assert.Equal(Money.Zero, groceries.CashOverspent);
        Assert.Equal(D(70), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void A_refund_in_the_same_month_reverses_the_move()
    {
        var month = WithCash()
            .Allocate(Nov, Groceries, 100)
            .Spend(CardA, Nov1, 60, Groceries)
            .Refund(CardA, Nov15, 20, Groceries)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(60), month.Category(Groceries).Available);
        Assert.Equal(D(40), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Paying_the_card_reduces_the_payment_category_and_nothing_else()
    {
        var before = WithCash().Allocate(Nov, Groceries, 100).Spend(CardA, Nov1, 100, Groceries);
        var after = WithCash().Allocate(Nov, Groceries, 100).Spend(CardA, Nov1, 100, Groceries)
            .Transfer(Cash, CardA, Nov15, 60);

        var b = before.Run(Nov, Dec);
        var a = after.Run(Nov, Dec);

        foreach (var m in new[] { Nov, Dec })
        {
            Assert.Equal(D(40), a.Month(m).Category(CardAPayment).Available);
            Assert.Equal(b.Month(m).Category(Groceries), a.Month(m).Category(Groceries));
            Assert.Equal(b.Month(m).Unallocated, a.Month(m).Unallocated);
            Assert.Equal(b.Month(m).Income, a.Month(m).Income);
            Assert.Equal(Money.Zero, a.Month(m).CashOverspent);
        }
    }

    [Fact]
    public void Paying_the_card_more_than_was_set_aside_is_cash_overspending_in_the_payment_category()
    {
        var result = WithCash().Allocate(Nov, Groceries, 50).Spend(CardA, Nov1, 100, Groceries)
            .Transfer(Cash, CardA, Nov15, 100)
            .Run(Nov, Dec);

        var payment = result.Month(Nov).Category(CardAPayment);
        Assert.Equal(D(-50), payment.Available);
        Assert.Equal(D(50), payment.CashOverspent);
        Assert.Equal(D(950), result.Month(Nov).Unallocated);
        Assert.Equal(D(900), result.Month(Dec).Unallocated);
        Assert.Equal(Money.Zero, result.Month(Dec).Category(CardAPayment).Carry);
    }

    [Fact]
    public void Credit_overspending_does_not_reduce_unallocated_and_the_category_restarts_at_zero()
    {
        var result = WithCash().Spend(CardA, Nov15, 80, Groceries).Run(Nov, Dec);

        Assert.Equal(D(1000), result.Month(Nov).Unallocated);
        Assert.Equal(D(1000), result.Month(Dec).Unallocated);
        Assert.Equal(Money.Zero, result.Month(Dec).Category(Groceries).Carry);
        Assert.Equal(Money.Zero, result.Month(Dec).Category(Groceries).Available);
    }

    [Fact]
    public void Two_cards_partly_funded_take_the_unfunded_part_from_the_lower_account_id_first()
    {
        // Overspent by 50; CardA sorts first, so it carries the whole 50 and moves 80 - 50 = 30.
        // Entries are added card B first to show input order does not matter.
        var month = WithCash()
            .Allocate(Nov, Groceries, 100)
            .Spend(CardB, Nov1, 70, Groceries)
            .Spend(CardA, Nov15, 80, Groceries)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(50), month.Category(Groceries).CreditOverspent);
        Assert.Equal(D(30), month.Category(CardAPayment).Available);
        Assert.Equal(D(70), month.Category(CardBPayment).Available);
    }

    [Fact]
    public void Two_cards_the_unfunded_part_spills_to_the_next_card_but_never_beyond_its_spend()
    {
        // Allocated 20, CardA 30, CardB 70: overspent 80. CardA gives up all 30, CardB gives up 50 and moves 20.
        var month = WithCash()
            .Allocate(Nov, Groceries, 20)
            .Spend(CardA, Nov1, 30, Groceries)
            .Spend(CardB, Nov1, 70, Groceries)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(80), month.Category(Groceries).CreditOverspent);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
        Assert.Equal(D(20), month.Category(CardBPayment).Available);
    }

    [Fact]
    public void One_card_spending_and_another_refunding_the_refunding_card_takes_its_whole_refund_back()
    {
        // November: CardB spends 30 funded, so CardB's payment category holds 30.
        // December: Groceries carries 0, gets 20 more, CardA spends 80 and CardB refunds 30.
        var result = WithCash()
            .Allocate(Nov, Groceries, 30)
            .Spend(CardB, Nov15, 30, Groceries)
            .Allocate(Dec, Groceries, 20)
            .Spend(CardA, Dec10, 80, Groceries)
            .Refund(CardB, Dec10, 30, Groceries)
            .Run(Nov, Dec);

        var dec = result.Month(Dec);
        var groceries = dec.Category(Groceries);
        // 0 carry + 20 allocated - 80 + 30 = -30 overspent; net card spend 50, so all 30 is credit overspending.
        Assert.Equal(D(-30), groceries.Available);
        Assert.Equal(D(30), groceries.CreditOverspent);
        Assert.Equal(Money.Zero, groceries.CashOverspent);
        // CardA (the only card with positive spend) carries the unfunded 30 and moves 50.
        Assert.Equal(D(50), dec.Category(CardAPayment).Available);
        // CardB is given no share and takes its whole 30 refund back out of its payment category.
        Assert.Equal(Money.Zero, dec.Category(CardBPayment).Available);
        Assert.Equal(D(20), groceries.MovedToPayments);
    }

    [Fact]
    public void Refund_in_a_later_month_for_a_funded_purchase_takes_the_money_back_from_the_payment_category()
    {
        var result = WithCash()
            .Allocate(Nov, Groceries, 100)
            .Spend(CardA, Nov15, 100, Groceries)
            .Refund(CardA, Dec10, 100, Groceries)
            .Run(Nov, Jan);

        var dec = result.Month(Dec);
        Assert.Equal(D(100), dec.Category(Groceries).Available);
        Assert.Equal(Money.Zero, dec.Category(CardAPayment).Available);
        Assert.Equal(Money.Zero, dec.CashOverspent);
        Assert.Equal(D(900), result.Month(Jan).Unallocated);
    }

    [Fact]
    public void Hand_worked_c_refund_after_the_card_was_paid_off_is_cash_overspending_in_the_payment_category()
    {
        // Allocate 100, spend it on the card, pay the card in full, then a 100 refund the next month.
        var result = WithCash()
            .Allocate(Nov, Groceries, 100)
            .Spend(CardA, Nov1, 100, Groceries)
            .Transfer(Cash, CardA, Nov15, 100)
            .Refund(CardA, Dec10, 100, Groceries)
            .Run(Nov, Jan);

        var dec = result.Month(Dec);
        Assert.Equal(D(100), dec.Category(Groceries).Available);
        Assert.Equal(D(-100), dec.Category(CardAPayment).Available);
        Assert.Equal(D(100), dec.Category(CardAPayment).CashOverspent);
        Assert.Equal(D(900), dec.Unallocated);
        Assert.Equal(D(800), result.Month(Jan).Unallocated);
        Assert.Equal(D(100), result.Month(Jan).Category(Groceries).Available);
    }

    [Fact]
    public void Refund_in_a_later_month_for_a_purchase_never_funded_adds_to_the_category_and_is_cash_overspending_in_the_payment_category()
    {
        // The take-back is uncapped (spec 2.4 step 4): the category gains 100, the payment category goes to -100.
        var result = WithCash()
            .Spend(CardA, Nov15, 100, Groceries)
            .Refund(CardA, Dec10, 100, Groceries)
            .Run(Nov, Jan);

        Assert.Equal(D(100), result.Month(Nov).Category(Groceries).CreditOverspent);
        var dec = result.Month(Dec);
        Assert.Equal(D(100), dec.Category(Groceries).Available);
        Assert.Equal(D(-100), dec.Category(CardAPayment).Available);
        Assert.Equal(D(100), dec.Category(CardAPayment).CashOverspent);
        Assert.Equal(D(900), result.Month(Jan).Unallocated);
    }

    [Fact]
    public void Card_entry_with_no_category_or_a_starting_balance_has_no_effect()
    {
        var result = WithCash()
            .Spend(CardA, Nov15, 100, category: null)
            .StartingBalance(CardB, Nov1, -500)
            .Run(Nov, Dec);

        Assert.All(result.Months, m => Assert.All(m.Categories, c => Assert.Equal(Money.Zero, c.Available)));
        Assert.Equal(D(1000), result.Month(Dec).Unallocated);
    }

    [Fact]
    public void A_card_to_card_balance_transfer_moves_payment_money_between_the_cards()
    {
        var month = WithCash()
            .Allocate(Nov, Groceries, 100)
            .Spend(CardA, Nov1, 100, Groceries)
            .Transfer(CardB, CardA, Nov15, 100)
            .Run(Nov, Nov).Month(Nov);

        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
        Assert.Equal(D(100), month.Category(CardBPayment).Available);
    }
}
