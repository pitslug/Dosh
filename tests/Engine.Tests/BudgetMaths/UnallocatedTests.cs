using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>Carry, cash overspending, Unallocated and FutureDraw (spec 2.4 steps 1 to 3 and the Unallocated formula).</summary>
public class UnallocatedTests
{
    [Fact]
    public void Hand_worked_b_cash_overspending_reduces_next_months_unallocated_and_the_category_restarts_at_zero()
    {
        // Cash starting balance 1,000.00, allocate 300.00, spend 350.00 in cash.
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, Groceries, 300)
            .Spend(Cash, Nov15, 350, Groceries)
            .Run(Nov, Dec);

        var nov = result.Month(Nov);
        Assert.Equal(D(-50), nov.Category(Groceries).Available);
        Assert.Equal(D(50), nov.Category(Groceries).CashOverspent);
        Assert.Equal(Money.Zero, nov.Category(Groceries).CreditOverspent);
        Assert.Equal(D(700), nov.Unallocated);

        var dec = result.Month(Dec);
        Assert.Equal(D(650), dec.Unallocated);
        Assert.Equal(Money.Zero, dec.Category(Groceries).Carry);
        Assert.Equal(Money.Zero, dec.Category(Groceries).Available);
    }

    [Fact]
    public void A_positive_balance_rolls_over_into_the_next_month()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, Groceries, 300)
            .Spend(Cash, Nov15, 120, Groceries)
            .Allocate(Dec, Groceries, 50)
            .Spend(Cash, Dec10, 30, Groceries)
            .Run(Nov, Jan);

        var dec = result.Month(Dec).Category(Groceries);
        Assert.Equal(D(180), dec.Carry);
        Assert.Equal(D(50), dec.Allocated);
        Assert.Equal(D(-30), dec.Activity);
        Assert.Equal(D(200), dec.Available);
        Assert.Equal(D(200), result.Month(Jan).Category(Groceries).Carry);
        Assert.Equal(D(650), result.Month(Jan).Unallocated);
    }

    [Fact]
    public void Allocating_to_a_future_month_reduces_todays_unallocated_when_no_future_income_covers_it()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Dec, Groceries, 200)
            .Run(Nov, Dec);

        Assert.Equal(D(200), result.Month(Nov).FutureDraw);
        Assert.Equal(D(800), result.Month(Nov).Unallocated);
        Assert.Equal(Money.Zero, result.Month(Dec).FutureDraw);
        Assert.Equal(D(800), result.Month(Dec).Unallocated);
        Assert.Equal(Money.Zero, result.Month(Nov).Category(Groceries).Available);
        Assert.Equal(D(200), result.Month(Dec).Category(Groceries).Available);
    }

    [Fact]
    public void Allocating_more_than_is_held_takes_unallocated_below_zero_in_that_month_and_an_earlier_one()
    {
        // 1,000.00 held; 1,200.00 allocated in November and 300.00 more in December, with no December income.
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, Groceries, 1200)
            .Allocate(Dec, Groceries, 300)
            .Run(Nov, Dec);

        Assert.Equal(D(300), result.Month(Nov).FutureDraw);
        Assert.Equal(D(-500), result.Month(Nov).Unallocated);
        Assert.Equal(D(-500), result.Month(Dec).Unallocated);
        Assert.Equal(D(1500), result.Month(Dec).Category(Groceries).Available);
    }

    [Fact]
    public void Allocating_to_a_future_month_does_not_reduce_todays_unallocated_when_that_months_income_covers_it()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Income(Cash, Dec10, 300)
            .Allocate(Dec, Groceries, 200)
            .Run(Nov, Dec);

        Assert.Equal(Money.Zero, result.Month(Nov).FutureDraw);
        Assert.Equal(D(1000), result.Month(Nov).Unallocated);
        Assert.Equal(D(1100), result.Month(Dec).Unallocated);
    }

    [Fact]
    public void Future_draw_takes_the_worst_point_across_several_later_months()
    {
        // December allocates 500 against 300 income; January allocates 400 against 100 income.
        // Draw by end of Dec is 200, by end of Jan 200 + 300 = 500. November keeps 1000 - 500.
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Income(Cash, Dec10, 300).Allocate(Dec, Groceries, 500)
            .Income(Cash, Jan10, 100).Allocate(Jan, Groceries, 400)
            .Run(Nov, Jan);

        Assert.Equal(D(500), result.Month(Nov).FutureDraw);
        Assert.Equal(D(500), result.Month(Nov).Unallocated);
        Assert.Equal(D(300), result.Month(Dec).FutureDraw);
        Assert.Equal(D(500), result.Month(Dec).Unallocated);
        Assert.Equal(D(500), result.Month(Jan).Unallocated);
    }

    [Fact]
    public void Months_after_the_last_data_month_are_still_calculated_when_asked_for()
    {
        var result = new Scenario().StartingBalance(Cash, Nov1, 1000).Allocate(Nov, Groceries, 100).Run(Nov, Feb);

        Assert.Equal(4, result.Months.Count);
        Assert.Equal(D(100), result.Month(Feb).Category(Groceries).Available);
        Assert.Equal(D(900), result.Month(Feb).Unallocated);
    }

    [Fact]
    public void Data_before_the_requested_range_is_still_counted()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, Groceries, 100)
            .Spend(Cash, Nov15, 150, Groceries)
            .Run(Dec, Dec);

        Assert.Single(result.Months);
        Assert.Equal(D(850), result.Month(Dec).Unallocated);
        Assert.Equal(Money.Zero, result.Month(Dec).Income); // December itself has no income
    }

    [Fact]
    public void An_uncategorised_cash_outflow_reduces_next_months_unallocated()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Spend(Cash, Nov15, 50, category: null)
            .Run(Nov, Dec);

        var bucket = result.Month(Nov).Category(Budgeting.Engine.BudgetMaths.BudgetCalculator.UncategorisedId);
        Assert.Equal(D(-50), bucket.Available);
        Assert.Equal(D(50), bucket.CashOverspent);
        Assert.Equal(D(1000), result.Month(Nov).Unallocated);
        Assert.Equal(D(950), result.Month(Dec).Unallocated);
    }

    [Fact]
    public void An_uncategorised_cash_outflow_stops_reducing_unallocated_once_categorised()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Allocate(Nov, Groceries, 100)
            .Spend(Cash, Nov15, 50, Groceries)
            .Run(Nov, Dec);

        var bucket = result.Month(Nov).Category(Budgeting.Engine.BudgetMaths.BudgetCalculator.UncategorisedId);
        Assert.Equal(Money.Zero, bucket.Available);
        Assert.Equal(Money.Zero, result.Month(Nov).CashOverspent);
        Assert.Equal(D(900), result.Month(Dec).Unallocated); // only the allocation, no overspending
        Assert.Equal(D(50), result.Month(Dec).Category(Groceries).Available);
    }

    [Fact]
    public void Every_month_reports_every_leaf_category_the_payment_categories_and_the_uncategorised_bucket_in_id_order()
    {
        var result = new Scenario().StartingBalance(Cash, Nov1, 10).Run(Nov, Nov);

        var ids = result.Month(Nov).Categories.Select(c => c.CategoryId).ToList();
        Assert.Equal(ids.OrderBy(i => i).ToList(), ids);
        Assert.Contains(Budgeting.Engine.BudgetMaths.BudgetCalculator.UncategorisedId, ids);
        Assert.Contains(CardAPayment, ids);
        Assert.Contains(MortgagePayment, ids);
        Assert.Contains(Power, ids);
        Assert.DoesNotContain(Utilities, ids); // a parent is a rollup, not a calculated row
    }

    [Fact]
    public void A_later_month_holding_only_loan_interest_does_not_move_an_earlier_months_unallocated()
    {
        // 1,000.00 held from November; 50.00 spent uncategorised in December (cash overspending); in January only loan
        // interest, which has no budget effect (owner, 3 December 2026). January is not a data month, so December's
        // overspending reaches Unallocated only from January itself, never November's FutureDraw.
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Spend(Cash, Dec10, 50, null)
            .Spend(Mortgage, Jan10, 20, null)
            .Run(Nov, Jan);

        Assert.Equal(Money.Zero, result.Month(Nov).FutureDraw);
        Assert.Equal(D(1000), result.Month(Nov).Unallocated);
        Assert.Equal(D(1000), result.Month(Dec).Unallocated);
        Assert.Equal(D(950), result.Month(Jan).Unallocated);
    }

    [Fact]
    public void A_later_month_holding_only_a_transfer_between_cash_accounts_does_not_move_an_earlier_months_unallocated()
    {
        var result = new Scenario()
            .StartingBalance(Cash, Nov1, 1000)
            .Spend(Cash, Dec10, 50, null)
            .Transfer(Cash, Savings, Jan10, 100)
            .Run(Nov, Jan);

        Assert.Equal(D(1000), result.Month(Nov).Unallocated);
    }

    [Fact]
    public void Only_entries_with_a_budget_effect_and_allocations_make_the_first_and_last_data_months()
    {
        var inputs = new Scenario()
            .Spend(Mortgage, Nov15, 20, null)          // loan interest: no effect
            .StartingBalance(CardA, Nov1, -300)         // a card's starting debt: no effect
            .Spend(Cash, Dec10, 50, Groceries)
            .Transfer(Cash, Savings, Feb1, 100)         // cash to cash: no effect
            .Spend(House, Feb1, 5, null)                // a tracking row: no effect
            .Inputs();

        var range = BudgetCalculator.DataMonths(inputs);
        Assert.Equal(Dec, range.First);
        Assert.Equal(Dec, range.Last);

        var withAllocation = new Scenario().Spend(Mortgage, Nov15, 20, null).Allocate(Jan, Groceries, 10).Inputs();
        Assert.Equal(Jan, BudgetCalculator.DataMonths(withAllocation).First);

        var empty = new Scenario().Spend(Mortgage, Nov15, 20, null).Inputs();
        Assert.Null(BudgetCalculator.DataMonths(empty).First);
        Assert.Null(BudgetCalculator.DataMonths(empty).Last);
    }
}
