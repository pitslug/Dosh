using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Reports;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;
using static Budgeting.Engine.Tests.Reports.ReportScenario;

namespace Budgeting.Engine.Tests.Reports;

/// <summary>
/// Which rows count as income and spending (spec 4.28): every entry is classified with the budget's own effect table, lone legs
/// judged over every entry, and only then kept by range and account; each gives at most one line from the first matching row of
/// 4.28's table. Every case runs through <see cref="ReportScenario.Lines"/>, which checks conservation.
/// </summary>
public class ReportLinesTests
{
    private static readonly Guid Uncategorised = BudgetCalculator.UncategorisedId;

    private static ReportLine Spending(long dollars, DateOnly date, Guid account, Guid category, ReportPayee payee, int index) =>
        new(ReportLineKind.Spending, D(dollars), date, account, category, payee, index);

    private static void AssertLines(ReportLine[] expected, IEnumerable<ReportLine> actual) => Assert.Equal(expected, actual.ToArray());

    private static ReportLine Income(long dollars, DateOnly date, Guid account, ReportPayee payee, int index) =>
        new(ReportLineKind.Income, D(dollars), date, account, null, payee, index);

    // ---- Row 1: a starting balance or a balancing row gives no line ----

    [Fact]
    public void A_starting_balance_gives_no_line_on_cash_a_card_or_a_loan()
    {
        var s = new ReportScenario();
        s.StartingBalance(Cash, Nov1, 1_000);
        s.StartingBalance(CardA, Nov1, -300);
        s.StartingBalance(Mortgage, Nov1, -400_000);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_card_starting_balance_carrying_a_category_still_gives_no_line()
    {
        // The budget gives it credit activity (2.4, first match wins); the reports' first row is the starting balance.
        var s = new ReportScenario();
        s.StartingBalance(CardA, Nov1, -300, Groceries);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_balancing_row_gives_no_line_on_cash_a_card_or_a_loan()
    {
        var s = new ReportScenario();
        s.Balancing(Cash, Nov15, 12, isIncome: true);
        s.Balancing(Cash, Nov15, -7, isIncome: true);
        s.Balancing(CardA, Nov15, -5);
        s.Balancing(Mortgage, Nov15, -3);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_balancing_row_a_person_has_categorised_on_cash_is_spending_under_its_category()
    {
        // IsBalancing says where the row came from; once it has a category the budget counts it as cash activity, and so do the
        // reports.
        var s = new ReportScenario();
        s.Income(Cash, Nov1, 5_000, Employer);
        s.Spend(Cash, Nov15, 250, Groceries);
        var fees = s.Balancing(Cash, Nov30, D(-87, -40), category: Fuel);

        var lines = s.November();
        Assert.Equal(new ReportLine(ReportLineKind.Spending, D(87, 40), Nov30, Cash, Fuel, ReportPayee.None, fees), lines.Single(l => l.EntryIndex == fees));
        Assert.Equal(D(337, 40), lines.Where(l => l.Kind == ReportLineKind.Spending).Aggregate(Money.Zero, (t, l) => t + l.Amount));
    }

    [Fact]
    public void A_balancing_row_a_person_has_categorised_on_a_card_is_spending_under_its_category()
    {
        var s = new ReportScenario();
        var fees = s.Balancing(CardA, Nov30, -12, category: Fuel);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(12, Nov30, CardA, Fuel, ReportPayee.None, fees), line);
    }

    [Fact]
    public void Categorised_balancing_rows_on_cash_and_a_card_add_up_under_their_category_as_the_budget_counts_them()
    {
        // The worked example: the budget shows Fuel -99.40 for November; the report's Fuel spending is 99.40.
        var s = new ReportScenario();
        s.Income(Cash, Nov1, 5_000, Employer);
        s.Spend(Cash, Nov15, 250, Groceries);
        s.Balancing(Cash, Nov30, D(-87, -40), category: Fuel);
        s.Balancing(CardA, Nov30, -12, category: Fuel);

        var fuel = s.November().Where(l => l.CategoryId == Fuel).Aggregate(Money.Zero, (t, l) => t + l.Amount);
        Assert.Equal(D(99, 40), fuel);
    }

    [Fact]
    public void A_balancing_row_on_cash_with_neither_a_category_nor_income_is_spending_under_Uncategorised()
    {
        // The reconcile made it income; taking the flag off with no category gives it cash activity on the Uncategorised bucket.
        var s = new ReportScenario();
        var row = s.Balancing(Cash, Nov15, -7);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(7, Nov15, Cash, Uncategorised, ReportPayee.None, row), line);
    }

    [Fact]
    public void A_balancing_row_switched_back_to_income_on_cash_keeps_the_effect_it_was_made_with_and_gives_no_line()
    {
        var s = new ReportScenario();
        s.Balancing(Cash, Nov15, -7, isIncome: true);
        s.Balancing(Cash, Nov15, 4, isIncome: true);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_balancing_row_made_one_leg_of_a_transfer_between_cash_accounts_gives_no_line_and_conservation_holds()
    {
        // As a whole transfer leg it is no longer the row the reconcile made: it moves money to the other account like any
        // transfer, so the change in cash balances counts it with its other leg (and nets to nothing).
        var s = new ReportScenario();
        var pair = Guid.NewGuid();
        s.Add(new LedgerEntry(Nov15, Cash, D(-30), null, Savings, TransferPairId: pair), balancing: true);
        s.Add(new LedgerEntry(Nov15, Savings, D(30), null, Cash, TransferPairId: pair));

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_balancing_row_on_a_card_made_one_leg_of_a_payment_from_cash_gives_no_line_and_conservation_holds()
    {
        var s = new ReportScenario();
        var pair = Guid.NewGuid();
        s.Add(new LedgerEntry(Nov15, CardA, D(40), null, Cash, TransferPairId: pair), balancing: true);
        s.Add(new LedgerEntry(Nov15, Cash, D(-40), null, CardA, TransferPairId: pair));

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_balancing_row_on_cash_made_the_income_leg_of_a_sale_from_a_tracking_account_is_income()
    {
        // Income on the cash leg of a whole transfer is a sale, not the row the reconcile made.
        var s = new ReportScenario();
        var pair = Guid.NewGuid();
        var cashLeg = s.Add(new LedgerEntry(Nov15, Cash, D(900), null, House, IsIncome: true, TransferPairId: pair), balancing: true);
        s.Add(new LedgerEntry(Nov15, House, D(-900), null, Cash, TransferPairId: pair));

        var line = Assert.Single(s.November());
        Assert.Equal(Income(900, Nov15, Cash, ReportPayee.TransferWith(House), cashLeg), line);
    }

    [Fact]
    public void A_lone_balancing_leg_on_cash_carrying_income_is_the_plain_row_the_reconcile_made_and_gives_no_line()
    {
        var s = new ReportScenario();
        s.Add(new LedgerEntry(Nov15, Cash, D(-6), null, Savings, IsIncome: true, TransferPairId: Guid.NewGuid()), balancing: true);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_balancing_row_with_no_category_on_a_card_or_a_loan_still_gives_no_line()
    {
        var s = new ReportScenario();
        s.Balancing(CardA, Nov15, -5);
        s.Balancing(CardA, Nov15, 6);
        s.Balancing(Mortgage, Nov15, -3);

        Assert.Empty(s.November());
    }

    // ---- Row 2: the cash leg of a whole transfer with a loan, with the income effect ----

    [Fact]
    public void A_loan_payment_stored_as_income_is_spending_of_the_whole_payment_under_the_loans_payment_category()
    {
        var s = new ReportScenario();
        var (cashLeg, _) = s.Transfer(Cash, Mortgage, Nov15, 2_000, isIncome: true);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(2_000, Nov15, Cash, MortgagePayment, ReportPayee.TransferWith(Mortgage), cashLeg), line);
    }

    [Fact]
    public void A_redraw_stored_as_income_is_minus_spending_under_the_loans_payment_category()
    {
        var s = new ReportScenario();
        var (_, cashLeg) = s.Transfer(Mortgage, Cash, Nov15, 500, isIncome: true);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(-500, Nov15, Cash, MortgagePayment, ReportPayee.TransferWith(Mortgage), cashLeg), line);
    }

    [Fact]
    public void A_loan_payment_stored_as_income_on_a_loan_with_no_payment_category_is_spending_under_Uncategorised()
    {
        var s = new ReportScenario();
        var (cashLeg, _) = s.Transfer(Cash, CarLoan, Nov15, 300, isIncome: true);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(300, Nov15, Cash, Uncategorised, ReportPayee.TransferWith(CarLoan), cashLeg), line);
    }

    [Fact]
    public void A_payment_stored_as_income_keeps_its_payee_when_it_has_one()
    {
        var s = new ReportScenario();
        var pair = Guid.NewGuid();
        var cashLeg = s.Add(new LedgerEntry(Nov15, Cash, D(-2_000), null, Mortgage, IsIncome: true, TransferPairId: pair), Bank);
        s.Add(new LedgerEntry(Nov15, Mortgage, D(2_000), null, Cash, TransferPairId: pair));

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(2_000, Nov15, Cash, MortgagePayment, ReportPayee.Of(Bank), cashLeg), line);
    }

    [Fact]
    public void A_lone_cash_leg_to_a_loan_stored_as_income_is_income_not_spending()
    {
        // The row is for the cash leg of a whole transfer; a lone leg is the plain row it is: income.
        var s = new ReportScenario();
        var leg = s.Lone(Cash, Mortgage, Nov15, 500, isIncome: true);

        var line = Assert.Single(s.November());
        Assert.Equal(Income(500, Nov15, Cash, ReportPayee.TransferWith(Mortgage), leg), line);
    }

    [Fact]
    public void A_loan_payment_carrying_both_a_category_and_income_is_spending_under_its_category()
    {
        // The effect table takes the category before income (2.4), so the cash leg has cash activity, not the income effect:
        // the loan-income row does not match and the cash-activity row does.
        var s = new ReportScenario();
        var (cashLeg, _) = s.Transfer(Cash, Mortgage, Nov15, 2_000, Groceries, isIncome: true);

        var line = Assert.Single(s.November());
        Assert.Equal(ReportLineKind.Spending, line.Kind);
        Assert.Equal(Groceries, line.CategoryId);
        Assert.Equal(Spending(2_000, Nov15, Cash, Groceries, ReportPayee.TransferWith(Mortgage), cashLeg), line);
    }

    // ---- Row 3: the income effect ----

    [Fact]
    public void Income_is_income_of_its_amount_under_its_payee()
    {
        var s = new ReportScenario();
        var pay = s.Income(Cash, Nov15, 3_000, Employer);
        var reversal = s.Add(new LedgerEntry(Nov15, Cash, D(-50), IsIncome: true), Employer);
        var nameless = s.Income(Savings, Nov15, 20);

        var lines = s.November();
        AssertLines(
            [
                Income(3_000, Nov15, Cash, ReportPayee.Of(Employer), pay),
                Income(-50, Nov15, Cash, ReportPayee.Of(Employer), reversal),
                Income(20, Nov15, Savings, ReportPayee.None, nameless),
            ],
            lines);
    }

    [Fact]
    public void A_sale_from_a_tracking_account_stored_as_income_is_income_under_the_other_account()
    {
        var s = new ReportScenario();
        var (_, cashLeg) = s.Transfer(House, Cash, Nov15, 10_000, isIncome: true);

        var line = Assert.Single(s.November());
        Assert.Equal(Income(10_000, Nov15, Cash, ReportPayee.TransferWith(House), cashLeg), line);
    }

    // ---- Row 4: cash activity on a category or on the Uncategorised bucket ----

    [Fact]
    public void Cash_spending_on_a_category_is_spending_of_minus_its_amount_under_that_category()
    {
        var s = new ReportScenario();
        var i = s.Spend(Cash, Nov15, 50, Groceries, Grocer);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(50, Nov15, Cash, Groceries, ReportPayee.Of(Grocer), i), line);
        Assert.Equal(Groceries.ToString("D"), line.CategoryKey);
        Assert.Equal(Grocer.ToString("D"), line.Payee.Key);
    }

    [Fact]
    public void Uncategorised_cash_spending_is_spending_under_Uncategorised_with_no_payee()
    {
        var s = new ReportScenario();
        var i = s.Spend(Cash, Nov15, 20, null);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(20, Nov15, Cash, Uncategorised, ReportPayee.None, i), line);
        Assert.Equal("uncategorised", line.CategoryKey);
        Assert.Equal("no-payee", line.Payee.Key);
    }

    [Fact]
    public void A_loan_payment_by_hand_is_spending_of_the_whole_repayment_under_the_loans_payment_category()
    {
        var s = new ReportScenario();
        var (cashLeg, _) = s.Transfer(Cash, Mortgage, Nov15, 2_000, MortgagePayment);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(2_000, Nov15, Cash, MortgagePayment, ReportPayee.TransferWith(Mortgage), cashLeg), line);
        Assert.Equal("transfer:" + Mortgage.ToString("D"), line.Payee.Key);
    }

    [Fact]
    public void A_redraw_by_hand_is_minus_spending_under_the_loans_payment_category()
    {
        var s = new ReportScenario();
        var (_, cashLeg) = s.Transfer(Mortgage, Cash, Nov15, 500, MortgagePayment);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(-500, Nov15, Cash, MortgagePayment, ReportPayee.TransferWith(Mortgage), cashLeg), line);
    }

    [Fact]
    public void A_payment_to_a_loan_with_no_payment_category_counts_under_the_category_its_cash_leg_holds()
    {
        var s = new ReportScenario();
        var (categorised, _) = s.Transfer(Cash, CarLoan, Nov15, 300, Groceries);
        var (bare, _) = s.Transfer(Cash, CarLoan, Nov15, 200);

        AssertLines(
            [
                Spending(300, Nov15, Cash, Groceries, ReportPayee.TransferWith(CarLoan), categorised),
                Spending(200, Nov15, Cash, Uncategorised, ReportPayee.TransferWith(CarLoan), bare),
            ],
            s.November());
    }

    [Fact]
    public void A_transfer_with_a_tracking_account_counts_under_its_cash_legs_category_or_Uncategorised()
    {
        var s = new ReportScenario();
        var (categorised, _) = s.Transfer(Cash, House, Nov15, 1_000, Groceries);
        var (bare, _) = s.Transfer(Cash, House, Nov15, 400);

        AssertLines(
            [
                Spending(1_000, Nov15, Cash, Groceries, ReportPayee.TransferWith(House), categorised),
                Spending(400, Nov15, Cash, Uncategorised, ReportPayee.TransferWith(House), bare),
            ],
            s.November());
    }

    // ---- Row 5: credit activity ----

    [Fact]
    public void Card_spending_counts_on_the_day_it_is_spent_under_its_category_and_a_card_refund_is_minus_spending()
    {
        var s = new ReportScenario();
        var spent = s.Spend(CardA, Nov15, 80, Groceries, Grocer);
        var refunded = s.Refund(CardA, Nov15, 30, Groceries, Grocer);

        AssertLines(
            [
                Spending(80, Nov15, CardA, Groceries, ReportPayee.Of(Grocer), spent),
                Spending(-30, Nov15, CardA, Groceries, ReportPayee.Of(Grocer), refunded),
            ],
            s.November());
    }

    // ---- Row 6: a card row with no category that is not a transfer leg, or is a lone one ----

    [Fact]
    public void Card_spending_not_yet_categorised_is_spending_under_Uncategorised()
    {
        var s = new ReportScenario();
        var i = s.Spend(CardA, Nov15, 45, null, Grocer);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(45, Nov15, CardA, Uncategorised, ReportPayee.Of(Grocer), i), line);
    }

    [Fact]
    public void A_lone_card_leg_with_no_category_is_spending_under_Uncategorised()
    {
        // The budget gives it no effect (debt not covered), yet it moves the card's balance, so the reports count it.
        var s = new ReportScenario();
        var leg = s.Lone(CardA, Cash, Nov15, 100);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(-100, Nov15, CardA, Uncategorised, ReportPayee.TransferWith(Cash), leg), line);
    }

    [Fact]
    public void A_lone_card_leg_with_a_category_is_card_spending_under_it()
    {
        var s = new ReportScenario();
        var leg = s.Lone(CardA, CardB, Nov15, -40, Groceries);

        var line = Assert.Single(s.November());
        Assert.Equal(Spending(40, Nov15, CardA, Groceries, ReportPayee.TransferWith(CardB), leg), line);
    }

    // ---- Row 7: payment activity and every other entry with no effect ----

    [Fact]
    public void Paying_a_card_gives_no_line()
    {
        var s = new ReportScenario();
        s.Transfer(Cash, CardA, Nov15, 300);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_transfer_between_cash_accounts_or_between_cards_gives_no_line()
    {
        var s = new ReportScenario();
        s.Transfer(Cash, Savings, Nov15, 700);
        s.Transfer(CardA, CardB, Nov15, 60);

        Assert.Empty(s.November());
    }

    [Fact]
    public void Loan_interest_and_a_tracking_accounts_own_rows_give_no_line()
    {
        var s = new ReportScenario();
        s.Spend(Mortgage, Nov15, 1_200, null, Bank);
        s.Spend(CarLoan, Nov15, 40, null);
        s.Refund(House, Nov15, 5_000, null);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_transfer_between_a_loan_and_a_tracking_account_gives_no_line()
    {
        var s = new ReportScenario();
        s.Transfer(Mortgage, House, Nov15, 20_000);
        s.Transfer(House, CarLoan, Nov15, 3_000);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_transfer_between_two_loans_gives_no_line()
    {
        var s = new ReportScenario();
        s.Transfer(Mortgage, Investment, Nov15, 15_000);
        s.Transfer(CarLoan, Mortgage, Nov15, 900);

        Assert.Empty(s.November());
    }

    [Fact]
    public void A_lone_loan_or_tracking_leg_gives_no_line()
    {
        var s = new ReportScenario();
        s.Lone(Mortgage, Cash, Nov15, 2_000);
        s.Lone(House, Cash, Nov15, -500);

        Assert.Empty(s.November());
    }

    // ---- Lone legs on each side ----

    [Fact]
    public void A_lone_cash_leg_counts_as_the_plain_row_it_is()
    {
        var s = new ReportScenario();
        var toSavings = s.Lone(Cash, Savings, Nov15, -100);
        var toCard = s.Lone(Cash, CardA, Nov15, -60, Groceries);
        var fromCard = s.Lone(Savings, CardB, Nov15, 25, isIncome: true);

        AssertLines(
            [
                Spending(100, Nov15, Cash, Uncategorised, ReportPayee.TransferWith(Savings), toSavings),
                Spending(60, Nov15, Cash, Groceries, ReportPayee.TransferWith(CardA), toCard),
                Income(25, Nov15, Savings, ReportPayee.TransferWith(CardB), fromCard),
            ],
            s.November());
    }

    [Fact]
    public void A_lone_cash_leg_to_a_tracking_account_counts_as_the_plain_row_it_is()
    {
        // As a plain row: with no category it is Uncategorised spending, with income it is income. Conservation alone cannot tell
        // income of x from spending of minus x, so the kinds are asserted.
        var s = new ReportScenario();
        var bare = s.Lone(Cash, House, Nov15, -400);
        var sale = s.Lone(Cash, House, Nov15, 900, isIncome: true);

        var lines = s.November();
        AssertLines(
            [
                Spending(400, Nov15, Cash, Uncategorised, ReportPayee.TransferWith(House), bare),
                Income(900, Nov15, Cash, ReportPayee.TransferWith(House), sale),
            ],
            lines);
        Assert.Equal(new[] { ReportLineKind.Spending, ReportLineKind.Income }, lines.Select(l => l.Kind).ToArray());
    }

    [Fact]
    public void A_leg_whose_partner_does_not_mirror_it_is_lone()
    {
        // Two legs share a pair id but not a date: each is lone, so each counts as the plain row it is.
        var s = new ReportScenario();
        var pair = Guid.NewGuid();
        var cashLeg = s.Add(new LedgerEntry(Nov15, Cash, D(-300), null, CardA, TransferPairId: pair));
        var cardLeg = s.Add(new LedgerEntry(Nov1, CardA, D(300), null, Cash, TransferPairId: pair));

        AssertLines(
            [
                Spending(-300, Nov1, CardA, Uncategorised, ReportPayee.TransferWith(Cash), cardLeg),
                Spending(300, Nov15, Cash, Uncategorised, ReportPayee.TransferWith(CardA), cashLeg),
            ],
            s.November().OrderBy(l => l.Date));
    }

    // ---- Every entry is judged before any filter ----

    [Fact]
    public void A_transfer_whose_other_leg_is_on_an_account_left_out_is_still_judged_as_a_whole_transfer()
    {
        var s = new ReportScenario();
        s.Transfer(Cash, CardA, Nov15, 300);
        var (loanPayment, _) = s.Transfer(Cash, Mortgage, Nov15, 2_000, isIncome: true);

        // Judged over the chosen account alone, the card payment's cash leg would be lone (Uncategorised spending) and the
        // loan payment's would be income.
        AssertLines(
            [Spending(2_000, Nov15, Cash, MortgagePayment, ReportPayee.TransferWith(Mortgage), loanPayment)],
            s.November(Cash));
        // And the card leg alone would be a lone card leg (Uncategorised spending); whole, it is a payment.
        Assert.Empty(s.November(CardA));
    }

    [Fact]
    public void A_lone_leg_stays_lone_and_a_whole_transfer_stays_whole_whatever_the_range()
    {
        // Two legs pair only on one date, so no range can hold one leg of a whole transfer without the other.
        var s = new ReportScenario();
        s.Transfer(Cash, CardA, Nov30, 300);
        var lone = s.Lone(Cash, CardA, Nov30, -50);
        ReportLine[] expected = [Spending(50, Nov30, Cash, Uncategorised, ReportPayee.TransferWith(CardA), lone)];

        AssertLines(expected, s.Lines(Nov30, Nov30));
        AssertLines(expected, s.Lines(Nov1, Dec20));
    }

    [Fact]
    public void Only_entries_dated_from_the_start_to_the_end_inclusive_on_the_chosen_accounts_give_lines()
    {
        var s = new ReportScenario();
        s.Spend(Cash, Oct31, 1, Groceries);
        var first = s.Spend(Cash, Nov1, 2, Groceries);
        var last = s.Spend(Cash, Nov30, 3, Groceries);
        s.Spend(Cash, Dec1, 4, Groceries);
        s.Spend(Savings, Nov15, 5, Groceries);
        var card = s.Spend(CardA, Nov15, 6, Fuel);

        AssertLines(
            [
                Spending(2, Nov1, Cash, Groceries, ReportPayee.None, first),
                Spending(3, Nov30, Cash, Groceries, ReportPayee.None, last),
                Spending(6, Nov15, CardA, Fuel, ReportPayee.None, card),
            ],
            s.November(Cash, CardA));
    }

    [Fact]
    public void Choosing_no_account_gives_no_line()
    {
        var s = new ReportScenario();
        s.Spend(Cash, Nov15, 10, Groceries);

        Assert.Empty(s.Lines(Nov1, Nov30, []));
    }

    [Fact]
    public void A_row_the_engine_refuses_fails_the_report_even_outside_the_range_and_the_accounts_chosen()
    {
        var s = new ReportScenario();
        s.Spend(Cash, Nov15, 10, Groceries);
        s.Add(new LedgerEntry(Dec10, CardA, D(100), IsIncome: true));

        Assert.Throws<ArgumentException>(() => ReportLines.Build(s.Inputs(), Nov1, Nov30, [Cash]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_card_transfer_with_a_loan_fails_the_report_from_either_leg(bool fromTheCardSide)
    {
        var s = new ReportScenario();
        if (fromTheCardSide) s.Lone(CardA, Mortgage, Dec10, -100);
        else s.Lone(Mortgage, CardA, Dec10, 100);

        Assert.Throws<ArgumentException>(() => ReportLines.Build(s.Inputs(), Nov1, Nov30, [Cash]));
    }

    [Fact]
    public void A_start_after_the_end_or_an_unknown_account_is_refused()
    {
        var s = new ReportScenario();
        Assert.Throws<ArgumentException>(() => ReportLines.Build(s.Inputs(), Nov30, Nov1, [Cash]));
        Assert.Throws<ArgumentException>(() => ReportLines.Build(s.Inputs(), Nov1, Nov30, [Id(0x999)]));
    }

    // ---- Card spending and its payment, splits, refunds ----

    [Fact]
    public void Card_spending_and_its_payment_in_one_range_count_the_spending_once()
    {
        var s = new ReportScenario();
        s.StartingBalance(Cash, Nov1, 1_000);
        var spent = s.Spend(CardA, Nov1, 120, Groceries, Grocer);
        s.Transfer(Cash, CardA, Nov15, 120);

        AssertLines([Spending(120, Nov1, CardA, Groceries, ReportPayee.Of(Grocer), spent)], s.November());
    }

    [Fact]
    public void Each_split_line_gives_its_own_line_under_its_parents_payee()
    {
        var s = new ReportScenario();
        var food = s.Spend(Cash, Nov15, 30, Groceries, Grocer);
        var fuel = s.Spend(Cash, Nov15, 20, Fuel, Grocer);
        var power = s.Spend(Cash, Nov15, 15, Power, Grocer);
        var cashOut = s.Add(new LedgerEntry(Nov15, Cash, D(5), IsIncome: true), Grocer);

        AssertLines(
            [
                Spending(30, Nov15, Cash, Groceries, ReportPayee.Of(Grocer), food),
                Spending(20, Nov15, Cash, Fuel, ReportPayee.Of(Grocer), fuel),
                Spending(15, Nov15, Cash, Power, ReportPayee.Of(Grocer), power),
                Income(5, Nov15, Cash, ReportPayee.Of(Grocer), cashOut),
            ],
            s.November());
    }

    [Fact]
    public void Refunds_beat_spending_a_category_refunded_more_than_it_spent_totals_below_zero()
    {
        var s = new ReportScenario();
        s.Spend(Cash, Nov1, 30, Groceries, Grocer);
        s.Refund(Cash, Nov15, 50, Groceries, Grocer);
        s.Refund(CardA, Nov15, 10, Groceries, Grocer);

        var total = s.November()
            .Where(l => l.CategoryId == Groceries)
            .Aggregate(Money.Zero, (sum, l) => sum + l.Amount);
        Assert.Equal(D(-30), total);
    }

    // ---- Each row of 2.4 through the conservation helper ----

    public static TheoryData<string> EffectRows()
    {
        var rows = new TheoryData<string>();
        foreach (var row in Shapes.Keys) rows.Add(row);
        return rows;
    }

    private static readonly Dictionary<string, Action<ReportScenario>> Shapes = new()
    {
        ["lone leg"] = s => { s.Lone(Cash, Savings, Nov15, -100); s.Lone(CardA, Cash, Nov15, 80); s.Lone(Mortgage, Cash, Nov15, 50); },
        ["cash starting balance"] = s => s.StartingBalance(Cash, Nov15, 1_000),
        ["cash with cash"] = s => s.Transfer(Cash, Savings, Nov15, 250),
        ["cash with a card"] = s => { s.Transfer(Cash, CardA, Nov15, 250); s.Transfer(CardB, Savings, Nov15, 40); },
        ["cash with a loan, with a category"] = s => { s.Transfer(Cash, Mortgage, Nov15, 2_000, MortgagePayment); s.Transfer(Mortgage, Cash, Nov15, 300, MortgagePayment); },
        ["cash with a tracking account, with a category"] = s => s.Transfer(Cash, House, Nov15, 600, Groceries),
        ["cash with a loan, income"] = s => { s.Transfer(Cash, Mortgage, Nov15, 2_000, isIncome: true); s.Transfer(CarLoan, Cash, Nov15, 300, isIncome: true); },
        ["cash with a tracking account, income"] = s => s.Transfer(House, Cash, Nov15, 9_000, isIncome: true),
        ["cash with a loan or tracking account, neither"] = s => { s.Transfer(Cash, Mortgage, Nov15, 700); s.Transfer(House, Cash, Nov15, 80); },
        ["cash income"] = s => { s.Income(Cash, Nov15, 3_000, Employer); s.Add(new LedgerEntry(Nov15, Cash, D(-40), IsIncome: true)); },
        ["cash with a category"] = s => { s.Spend(Cash, Nov15, 55, Groceries); s.Refund(Cash, Nov15, 5, Groceries); },
        ["cash with none"] = s => s.Spend(Cash, Nov15, 35, null),
        ["card transfer leg"] = s => s.Transfer(CardA, CardB, Nov15, 75),
        ["card with a category"] = s => { s.Spend(CardA, Nov15, 90, Groceries); s.Refund(CardB, Nov15, 15, Fuel); },
        ["card starting balance or no category"] = s => { s.StartingBalance(CardA, Nov15, -500); s.Spend(CardB, Nov15, 25, null); },
        ["loan or tracking, anything"] = s => { s.Spend(Mortgage, Nov15, 1_100, null); s.Refund(House, Nov15, 4_000, null); s.Transfer(Mortgage, House, Nov15, 900); s.Transfer(Mortgage, Investment, Nov15, 300); },
        ["balancing rows"] = s => { s.Balancing(Cash, Nov15, 9, isIncome: true); s.Balancing(CardA, Nov15, -4); s.Balancing(Mortgage, Nov15, 2); },
        ["balancing rows a person has changed"] = s =>
        {
            s.Balancing(Cash, Nov15, D(-87, -40), category: Fuel);
            s.Balancing(CardA, Nov15, -12, category: Fuel);
            s.Balancing(Savings, Nov15, -7);
            var pair = Guid.NewGuid();
            s.Add(new LedgerEntry(Nov15, Cash, D(-30), null, Savings, TransferPairId: pair), balancing: true);
            s.Add(new LedgerEntry(Nov15, Savings, D(30), null, Cash, TransferPairId: pair));
            var payment = Guid.NewGuid();
            s.Add(new LedgerEntry(Nov15, CardA, D(40), null, Cash, TransferPairId: payment), balancing: true);
            s.Add(new LedgerEntry(Nov15, Cash, D(-40), null, CardA, TransferPairId: payment));
            var sale = Guid.NewGuid();
            s.Add(new LedgerEntry(Nov15, Cash, D(900), null, House, IsIncome: true, TransferPairId: sale), balancing: true);
            s.Add(new LedgerEntry(Nov15, House, D(-900), null, Cash, TransferPairId: sale));
            s.Add(new LedgerEntry(Nov15, Cash, D(-6), null, Savings, IsIncome: true, TransferPairId: Guid.NewGuid()), balancing: true);
        },
    };

    [Theory]
    [MemberData(nameof(EffectRows))]
    public void Income_less_spending_equals_the_change_in_cash_and_card_balances_for_each_row_of_the_effect_table(string row)
    {
        var s = new ReportScenario();
        s.StartingBalance(Cash, Nov1, 5_000);
        s.StartingBalance(CardA, Nov1, -200);
        Shapes[row](s);

        s.November(); // checks conservation over November and over every entry's dates
    }

    [Fact]
    public void Income_less_spending_equals_the_change_in_cash_and_card_balances_over_any_range_of_a_mixed_budget()
    {
        var s = new ReportScenario();
        s.StartingBalance(Cash, Oct31, 4_000);
        s.StartingBalance(CardA, Oct31, -150);
        s.StartingBalance(Mortgage, Oct31, -300_000);
        s.Income(Cash, Nov1, 3_000, Employer);
        s.Spend(CardA, Nov1, 200, Groceries, Grocer);
        s.Spend(CardB, Nov15, 60, null);
        s.Transfer(Cash, CardA, Nov15, 350);
        s.Transfer(Cash, Mortgage, Nov15, 2_000, MortgagePayment);
        s.Spend(Mortgage, Nov30, 1_250, null);
        s.Transfer(Mortgage, Cash, Dec1, 400, isIncome: true);
        s.Lone(CardB, Cash, Dec10, 30);
        s.Balancing(Cash, Dec10, -3, isIncome: true);
        s.Spend(Savings, Dec20, 90, Power);
        s.Transfer(House, Cash, Dec20, 5_000, isIncome: true);

        foreach (var (from, to) in new[] { (Oct31, Dec20), (Nov1, Nov30), (Nov15, Dec10), (Dec1, Dec1), (Dec10, Dec20) })
            ReportConservation.AssertHolds(s.Inputs(), from, to);
        s.Lines(Oct31, Dec20);
    }
}
