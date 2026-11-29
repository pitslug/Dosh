using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>Input the calculation refuses rather than guessing at.</summary>
public class InvalidInputTests
{
    private static void AssertRejected(Scenario s, int from = Nov, int to = Nov) =>
        Assert.Throws<ArgumentException>(() => BudgetCalculator.Calculate(s.Inputs(), from, to));

    [Fact]
    public void An_allocation_to_a_category_with_line_items_throws() =>
        AssertRejected(new Scenario().Allocate(Nov, Utilities, 10));

    [Fact]
    public void Spending_on_a_category_with_line_items_throws() =>
        AssertRejected(new Scenario().Spend(Cash, Nov15, 10, Utilities));

    [Fact]
    public void An_allocation_to_an_unknown_category_throws() =>
        AssertRejected(new Scenario().Allocate(Nov, Id(0x999), 10));

    [Fact]
    public void An_allocation_to_the_uncategorised_bucket_throws() =>
        AssertRejected(new Scenario().Allocate(Nov, BudgetCalculator.UncategorisedId, 10));

    [Fact]
    public void A_real_category_using_the_reserved_uncategorised_id_throws()
    {
        var s = new Scenario();
        s.Categories.Add(new Category(BudgetCalculator.UncategorisedId, CategoryKind.Normal));
        AssertRejected(s);
    }

    [Fact]
    public void An_entry_on_an_unknown_account_throws() =>
        AssertRejected(new Scenario().Spend(Id(0x998), Nov15, 10, Groceries));

    [Fact]
    public void A_transfer_to_an_unknown_account_throws() =>
        AssertRejected(new Scenario().Transfer(Cash, Id(0x998), Nov15, 10));

    [Fact]
    public void A_transfer_to_the_same_account_throws()
    {
        var s = new Scenario();
        s.Entries.Add(new LedgerEntry(Nov15, Cash, D(10), TransferAccountId: Cash));
        AssertRejected(s);
    }

    [Fact]
    public void Card_spending_categorised_to_a_payment_category_throws() =>
        AssertRejected(new Scenario().Spend(CardA, Nov15, 10, CardBPayment));

    [Fact]
    public void A_card_without_a_card_payment_category_throws()
    {
        var s = new Scenario();
        s.Accounts.Add(new Account(Id(0x13), AccountKind.CreditCard));
        AssertRejected(s);
    }

    [Fact]
    public void A_card_whose_payment_category_is_not_a_card_payment_category_throws()
    {
        var s = new Scenario();
        s.Accounts.Add(new Account(Id(0x13), AccountKind.CreditCard, Groceries));
        AssertRejected(s);
    }

    [Fact]
    public void A_cash_account_with_a_payment_category_throws()
    {
        var s = new Scenario();
        s.Accounts.Add(new Account(Id(0x03), AccountKind.Cash, CardAPayment));
        AssertRejected(s);
    }

    [Fact]
    public void Duplicate_account_ids_throw()
    {
        var s = new Scenario();
        s.Accounts.Add(new Account(Cash, AccountKind.Cash));
        AssertRejected(s);
    }

    [Fact]
    public void Duplicate_category_ids_throw()
    {
        var s = new Scenario();
        s.Categories.Add(new Category(Groceries, CategoryKind.Normal));
        AssertRejected(s);
    }

    [Theory]
    [InlineData(202613, 202613)]
    [InlineData(202600, 202601)]
    [InlineData(202612, 202611)]
    public void An_invalid_or_backwards_month_range_throws(int from, int to) =>
        AssertRejected(new Scenario(), from, to);

    [Fact]
    public void An_allocation_with_an_invalid_month_throws() =>
        AssertRejected(new Scenario().Allocate(202699, Groceries, 10));
}
