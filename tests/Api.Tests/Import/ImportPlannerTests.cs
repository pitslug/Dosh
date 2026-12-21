using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Needs;
using static Budgeting.Api.Tests.Import.PlannerKit;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The planner (SPEC 4.11), pure, with invented exports: what every account, category, transaction, target and
/// allocation becomes, what stops a plan, and the plan hash. No database, no HTTP.
/// </summary>
public class ImportPlannerTests
{
    // ---------------------------------------------------------------- accounts

    [Theory]
    [InlineData("checking", true, AccountGroup.Cash)]
    [InlineData("savings", true, AccountGroup.Cash)]
    [InlineData("cash", true, AccountGroup.Cash)]
    [InlineData("creditCard", true, AccountGroup.Credit)]
    [InlineData("lineOfCredit", true, AccountGroup.Credit)]
    [InlineData("mortgage", true, AccountGroup.Loan)]
    [InlineData("autoLoan", true, AccountGroup.Loan)]
    [InlineData("studentLoan", true, AccountGroup.Loan)]
    [InlineData("personalLoan", true, AccountGroup.Loan)]
    [InlineData("medicalDebt", true, AccountGroup.Loan)]
    [InlineData("otherDebt", false, AccountGroup.Loan)]
    [InlineData("otherAsset", false, AccountGroup.Tracking)]
    [InlineData("otherLiability", false, AccountGroup.Tracking)]
    [InlineData("checking", false, AccountGroup.Tracking)]
    [InlineData("creditCard", false, AccountGroup.Tracking)]
    public void Each_account_kind_becomes_the_group_the_spec_gives(string type, bool onBudget, AccountGroup expected)
    {
        var x = new ExportBuilder();
        x.Account("Invented account", type, onBudget);
        var account = Assert.Single(Plan(x).Accounts);
        Assert.Equal(expected, account.Group);
        Assert.Equal(expected == AccountGroup.Tracking ? TrackingKind.Other : null, account.TrackingKind);
    }

    [Fact]
    public void A_tracking_account_gets_one_valuation_of_its_balance_and_none_of_its_own_rows()
    {
        var x = new ExportBuilder();
        var house = x.Account("Invented House", "otherAsset", onBudget: false);
        var row = x.Tx(house, 45_000_000, payee: "Valuer");
        var plan = Plan(x);
        Assert.Equal(45_000_000, Assert.Single(plan.Accounts).ValuationCents);
        Assert.False(Lands(plan, row));
        Assert.Contains("tracking-activity-not-landed", Codes(plan));
    }

    [Fact]
    public void A_loan_comes_with_no_terms_and_the_report_says_to_enter_them()
    {
        var x = new ExportBuilder();
        x.Account("Invented Car Loan", "autoLoan");
        var plan = Plan(x);
        Assert.Contains(plan.Items, i => i.Code == "loan-without-terms" && i.Text.Contains("rate and repayment"));
    }

    [Fact]
    public void A_closed_account_at_zero_is_closed_after_import_and_one_with_money_is_left_open_and_listed()
    {
        var x = new ExportBuilder();
        x.Account("Old Zero", closed: true);
        var open = x.Account("Old With Money", closed: true);
        x.Tx(open, 1500, payee: "Someone", categoryId: x.Category(x.Group("Spending"), "Bits"));
        var plan = Plan(x);
        Assert.True(plan.Accounts.Single(a => a.Name == "Old Zero").CloseAfter);
        Assert.False(plan.Accounts.Single(a => a.Name == "Old With Money").CloseAfter);
        Assert.Contains("account-left-open", Codes(plan, open));
    }

    // ---------------------------------------------------------------- checking the export

    [Fact]
    public void Milliunits_that_are_not_whole_cents_stop_the_plan()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Tx(cash, 0, milliunits: -12345);
        Assert.Contains("whole number of cents", Stopped(x));
    }

    [Fact]
    public void An_extreme_amount_stops_the_plan()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Tx(cash, ImportPlanner.MaxCents + 1);
        Assert.Contains("largest amount", Stopped(x));
    }

    [Fact]
    public void A_bad_id_stops_the_plan()
    {
        var x = new ExportBuilder();
        x.Account("Everyday", id: "not a valid id!");
        Assert.Contains("expected form", Stopped(x));
    }

    [Fact]
    public void A_duplicate_id_stops_the_plan()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Tx(cash, -100, id: "tx-same");
        x.Tx(cash, -200, id: "tx-same");
        Assert.Contains("share the id", Stopped(x));
    }

    [Theory]
    [InlineData("2026-13-01")]
    [InlineData("1899-12-31")]
    [InlineData("3000-01-01")]
    [InlineData("05/11/2026")]
    public void A_bad_date_stops_the_plan(string date)
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Tx(cash, -100, date: date);
        Assert.Contains("date", Stopped(x));
    }

    [Fact]
    public void An_id_ending_in_a_newline_stops_the_plan()
    {
        var x = new ExportBuilder();
        x.Account("Everyday", id: "acct-everyday\n");
        Assert.Contains("expected form", Stopped(x));
        Assert.False(ImportPlanner.IsValidId("acct-everyday\n"));
    }

    [Fact]
    public void An_export_with_transactions_and_no_category_marked_internal_stops_the_plan_because_income_cannot_be_found()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var group = x.Group("Internal Master Category");
        x.Tx(cash, 1000, payee: "Employer", categoryId: x.Category(group, "Inflow: Ready to Assign"));
        Assert.Contains("the category YNAB uses for income could not be found", Stopped(x));
    }

    [Fact]
    public void A_transaction_whose_account_is_not_in_the_export_is_listed_as_not_brought_across()
    {
        var x = new ExportBuilder();
        x.Account("Everyday");
        var stray = x.Tx("acct-nowhere", -1000, payee: "Shop");
        x.Tx("acct-nowhere", -2000, payee: "Shop");
        x.Tx("acct-elsewhere", -3000, payee: "Shop");
        var plan = Plan(x);
        Assert.False(Lands(plan, stray));
        var item = Assert.Single(plan.Items, i => i.Code == "row-account-not-in-export");
        Assert.Equal("acct-elsewhere,acct-nowhere", item.SourceId);
        Assert.StartsWith("3 transactions", item.Text);
    }

    [Fact]
    public void A_payee_the_export_does_not_have_is_listed_and_the_row_lands_without_one()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var id = x.Tx(cash, -1000, categoryId: x.Category(x.Group("Spending"), "Food"));
        x.Set(id, nameof(Budgeting.Api.Import.Ynab.YnabTransaction.PayeeId), "payee-vanished");
        var plan = Plan(x);
        Assert.Null(Created(plan, id).Payee);
        Assert.Contains("payee-not-in-export", Codes(plan, id));
    }

    [Fact]
    public void A_name_or_memo_cut_at_its_limit_never_ends_half_way_through_a_surrogate_pair()
    {
        // An emoji is two chars: placed so the limit falls between them, the cut must step back before it.
        var name = new string('n', FieldLimits.Name - 1) + char.ConvertFromUtf32(0x1F525) + "tail";
        var memo = new string('m', FieldLimits.Memo - 1) + char.ConvertFromUtf32(0x1F525) + "tail";
        var x = new ExportBuilder();
        var cash = x.Account(name);
        var id = x.Tx(cash, -1000, categoryId: x.Category(x.Group("Spending"), "Food"), memo: memo);
        var plan = Plan(x);

        Assert.Equal(new string('n', FieldLimits.Name - 1), Assert.Single(plan.Accounts).Name);
        Assert.Equal(new string('m', FieldLimits.Memo - 1), Created(plan, id).Memo);
    }

    [Fact]
    public void A_scheduled_transactions_memo_is_cut_to_the_memo_limit_in_the_report()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var id = x.ScheduledTx(cash, -5000, "monthly", "2026-12-01");
        typeof(Budgeting.Api.Import.Ynab.YnabScheduledTransaction).GetProperty("Memo")!.SetValue(x.Scheduled.Single(), new string('m', 3000));
        var plan = Plan(x);
        var item = plan.Items.Single(i => i.Code == "possible-bill-or-pay" && i.SourceId == id);
        Assert.True(item.Text.Length < FieldLimits.Memo + 200, $"{item.Text.Length}");
        Assert.DoesNotContain("memo-cut", Codes(plan));
    }

    [Fact]
    public void A_currency_without_two_decimal_places_stops_the_plan()
    {
        var x = new ExportBuilder { DecimalDigits = 3 };
        x.Account("Everyday");
        Assert.Contains("two decimal places", Stopped(x));
    }

    [Fact]
    public void An_export_whose_transactions_do_not_add_up_to_an_accounts_balance_is_planned_with_a_warning_not_stopped()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Tx(cash, -2500, payee: "Shop");
        x.Balance(cash, -2000);
        var plan = Plan(x);
        Assert.Equal((cash, -2500L, -2000L), Assert.Single(plan.Unbalanced) is var l ? (l.AccountId, l.TransactionsCents, l.SourceCents) : default);
    }

    // ---------------------------------------------------------------- state

    [Fact]
    public void Not_approved_and_cleared_lands_uncleared_and_waiting_for_approval()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var food = x.Category(x.Group("Everyday spending"), "Groceries");
        var id = x.Tx(cash, -4200, payee: "Grocer", categoryId: food, cleared: "cleared", approved: false);
        var row = Created(Plan(x), id);
        Assert.Equal((TransactionState.Uncleared, true), (row.State, row.NeedsApproval));
        Assert.Equal(food, row.Category!.SourceId);
    }

    [Fact]
    public void A_plain_loan_row_with_no_category_lands_as_the_source_has_it_and_is_not_listed_but_a_card_row_still_waits()
    {
        var x = new ExportBuilder();
        var loan = x.Account("Home Loan", "mortgage");
        var card = x.Account("Visa", "creditCard");
        var (_, uncategorised) = x.Internals();
        var interest = x.Tx(loan, -180_000, "2026-11-01", payee: "Interest", categoryId: uncategorised, cleared: "cleared", approved: true);
        var gift = x.Tx(loan, 2_500_000, "2026-11-02", payee: "Family gift", cleared: "uncleared", approved: true);
        var unapproved = x.Tx(loan, -1_500, "2026-11-03", payee: "Fee", cleared: "cleared", approved: false);
        var cafe = x.Tx(card, -4_500, "2026-11-04", payee: "Cafe", categoryId: uncategorised, cleared: "cleared", approved: true);
        var plan = Plan(x);

        Assert.Equal((TransactionState.Cleared, false, (CategoryRef?)null), (Created(plan, interest).State, Created(plan, interest).NeedsApproval, Created(plan, interest).Category));
        Assert.Equal((TransactionState.Uncleared, false), (Created(plan, gift).State, Created(plan, gift).NeedsApproval));
        Assert.Equal((TransactionState.Uncleared, true), (Created(plan, unapproved).State, Created(plan, unapproved).NeedsApproval));
        foreach (var id in new[] { interest, gift, unapproved }) Assert.DoesNotContain("approved-without-category", Codes(plan, id));
        Assert.Equal((TransactionState.Uncleared, true), (Created(plan, cafe).State, Created(plan, cafe).NeedsApproval));
        Assert.Contains("approved-without-category", Codes(plan, cafe));
        AssertEveryRowPassesTheShapeRules(plan);
    }

    [Fact]
    public void Approved_cleared_and_uncategorised_lands_uncleared_and_is_listed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (_, uncategorised) = x.Internals();
        var id = x.Tx(cash, -4200, payee: "Grocer", categoryId: uncategorised, cleared: "cleared", approved: true);
        var plan = Plan(x);
        var row = Created(plan, id);
        Assert.Equal((TransactionState.Uncleared, true, (CategoryRef?)null), (row.State, row.NeedsApproval, row.Category));
        Assert.Contains("approved-without-category", Codes(plan, id));
    }

    [Fact]
    public void Approved_and_reconciled_with_a_category_lands_reconciled_and_the_account_gets_one_reconciliation()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", lastReconciledAt: "2026-11-15T03:00:00Z");
        var food = x.Category(x.Group("Everyday spending"), "Groceries");
        var a = x.Tx(cash, -4200, payee: "Grocer", categoryId: food, cleared: "reconciled");
        x.Tx(cash, -800, payee: "Grocer", categoryId: food, cleared: "reconciled");
        x.Tx(cash, -100, payee: "Grocer", categoryId: food, cleared: "cleared");
        var plan = Plan(x);
        Assert.Equal((TransactionState.Reconciled, false), (Created(plan, a).State, Created(plan, a).NeedsApproval));
        var reconciliation = Assert.Single(plan.Accounts).Reconciliation!;
        Assert.Equal((new DateTimeOffset(2026, 11, 15, 3, 0, 0, TimeSpan.Zero), -5000L), (reconciliation.At, reconciliation.BalanceCents));
    }

    // ---------------------------------------------------------------- transfers

    [Fact]
    public void A_transfer_is_one_pair_with_each_legs_own_state_and_memo()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var savings = x.Account("Savings", "savings");
        var (from, to) = x.Transfer(cash, savings, -50_000, fromCleared: "cleared", toCleared: "uncleared", toApproved: false,
            fromMemo: "to savings", toMemo: "from everyday");
        var plan = Plan(x);
        var row = Assert.Single(plan.Creates).Row;
        Assert.Equal(ImportPlanner.ImportIdPrefix + from, row.ImportId);
        Assert.Equal((-50_000L, TransactionState.Cleared, false, "to savings", (PayeeRef?)null), (row.AmountCents, row.State, row.NeedsApproval, row.Memo, row.Payee));
        var side = row.Transfer!;
        Assert.Equal((ImportPlanner.ImportIdPrefix + to, TransactionState.Uncleared, true, "from everyday"), (side.ImportId, side.State, side.NeedsApproval, side.Memo));
        Assert.Null(row.Category);
    }

    [Fact]
    public void A_card_to_card_transfer_lands_as_a_pair()
    {
        var x = new ExportBuilder();
        var a = x.Account("Card One", "creditCard");
        var b = x.Account("Card Two", "creditCard");
        var (from, _) = x.Transfer(a, b, -30_000);
        Assert.NotNull(Created(Plan(x), from).Transfer);
    }

    [Fact]
    public void A_cash_to_loan_transfer_keeps_its_category_on_the_cash_side()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var loan = x.Account("Car Loan", "autoLoan");
        var repayments = x.Category(x.Group("Debts"), "Car repayments");
        var (_, toLoan) = x.Transfer(loan, cash, 60_000, toCategoryId: repayments, fromCleared: "cleared", toCleared: "cleared");
        var plan = Plan(x);
        var row = Created(plan, toLoan);
        Assert.Equal(repayments, row.Category!.SourceId);
        Assert.NotNull(row.Transfer);
        Assert.Equal(TransactionState.Cleared, row.State);
    }

    [Fact]
    public void A_card_to_loan_transfer_lands_as_two_plain_rows_and_is_listed()
    {
        var x = new ExportBuilder();
        var card = x.Account("Card", "creditCard");
        var loan = x.Account("Car Loan", "autoLoan");
        var (from, to) = x.Transfer(card, loan, -40_000);
        var plan = Plan(x);
        foreach (var id in new[] { from, to })
        {
            var row = Created(plan, id);
            Assert.Null(row.Transfer);
            Assert.Equal((TransactionState.Uncleared, true, (CategoryRef?)null), (row.State, row.NeedsApproval, row.Category));
            Assert.Contains("rule-TransferNotAllowed", Codes(plan, id));
        }
    }

    [Fact]
    public void A_transfer_with_a_tracking_account_lands_as_a_pair_from_either_side()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var shares = x.Account("Shares", "otherAsset", onBudget: false);
        var investing = x.Category(x.Group("Saving"), "Investing");
        var (out1, _) = x.Transfer(cash, shares, -10_000, categoryId: investing, fromCleared: "cleared");
        var (_, in1) = x.Transfer(shares, cash, -5_000, toCategoryId: investing, toCleared: "cleared");
        var plan = Plan(x);
        Assert.NotNull(Created(plan, out1).Transfer);
        Assert.NotNull(Created(plan, in1).Transfer);
        AssertEveryRowPassesTheShapeRules(plan);
    }

    [Fact]
    public void A_card_to_tracking_transfer_lands_the_card_side_as_a_plain_row_and_not_the_tracking_side()
    {
        var x = new ExportBuilder();
        var card = x.Account("Card", "creditCard");
        var shares = x.Account("Shares", "otherAsset", onBudget: false);
        var (from, to) = x.Transfer(card, shares, -10_000);
        var plan = Plan(x);
        Assert.Null(Created(plan, from).Transfer);
        Assert.Single(plan.Creates);
        Assert.DoesNotContain(plan.Creates, c => c.Row.ImportId == ImportPlanner.ImportIdPrefix + to);
    }

    [Fact]
    public void A_transfer_between_two_tracking_accounts_is_not_landed()
    {
        var x = new ExportBuilder();
        var a = x.Account("Shares", "otherAsset", onBudget: false);
        var b = x.Account("House", "otherAsset", onBudget: false);
        x.Transfer(a, b, -10_000);
        var plan = Plan(x);
        Assert.Empty(plan.Creates);
        Assert.Contains("tracking-activity-not-landed", Codes(plan));
    }

    [Fact]
    public void Transfer_sides_that_disagree_land_as_plain_rows()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var savings = x.Account("Savings", "savings");
        var (from, to) = x.Transfer(cash, savings, -50_000);
        x.Transactions.Single(t => t.Id == to).GetType().GetProperty("Amount")!.SetValue(x.Transactions.Single(t => t.Id == to), 49_990_0L);
        var plan = Plan(x);
        Assert.Null(Created(plan, from).Transfer);
        Assert.Null(Created(plan, to).Transfer);
        Assert.Contains("transfer-sides-disagree", Codes(plan, from));
    }

    [Fact]
    public void A_transfer_whose_other_account_is_not_in_the_export_lands_as_a_plain_row()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var gone = x.Account("Gone");
        var (from, _) = x.Transfer(cash, gone, -50_000);
        x.Accounts.RemoveAll(a => a.Id == gone);
        x.Transactions.RemoveAll(t => t.AccountId == gone);
        var plan = Plan(x);
        Assert.Null(Created(plan, from).Transfer);
        Assert.Contains("transfer-account-not-in-export", Codes(plan, from));
    }

    // ---------------------------------------------------------------- splits

    [Fact]
    public void A_split_becomes_a_split_with_one_line_per_line()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var group = x.Group("Everyday spending");
        var food = x.Category(group, "Groceries");
        var home = x.Category(group, "Household");
        var id = x.Split(cash, -9000, "2026-11-07", "Big Shop", (food, -6000, null), (home, -3000, null));
        var row = Created(Plan(x), id);
        Assert.Equal(2, row.Splits!.Count);
        Assert.Equal([-6000L, -3000L], row.Splits.Select(l => l.AmountCents));
        Assert.Null(row.Category);
        Assert.Equal(TransactionState.Cleared, row.State);
    }

    [Fact]
    public void A_split_with_an_income_line_lands_as_a_plain_row_and_is_listed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var food = x.Category(x.Group("Spending"), "Groceries");
        var id = x.Split(cash, -1000, "2026-11-07", "Shop", (food, -3000, null), (inflow, 2000, null));
        var plan = Plan(x);
        AssertPlain(plan, id, "split-income-line");
    }

    [Fact]
    public void A_split_with_an_uncategorised_line_lands_as_a_plain_row_and_is_listed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (_, uncategorised) = x.Internals();
        var food = x.Category(x.Group("Spending"), "Groceries");
        var id = x.Split(cash, -5000, "2026-11-07", "Shop", (food, -3000, null), (uncategorised, -2000, null));
        AssertPlain(Plan(x), id, "rule-SplitLineWithoutCategory");
    }

    [Fact]
    public void A_split_whose_lines_do_not_add_up_lands_as_a_plain_row_and_is_listed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var food = x.Category(x.Group("Spending"), "Groceries");
        var id = x.Split(cash, -5000, "2026-11-07", "Shop", (food, -3000, null), (food, -1000, null));
        AssertPlain(Plan(x), id, "rule-SplitLinesDoNotAddUp");
    }

    [Fact]
    public void A_split_with_a_transfer_line_and_the_other_side_of_that_line_land_as_plain_rows()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var savings = x.Account("Savings", "savings");
        var food = x.Category(x.Group("Spending"), "Groceries");
        var id = x.Split(cash, -5000, "2026-11-07", "Shop", (food, -3000, null), (null, -2000, savings));
        var line = x.Subtransactions.Single(s => s.TransferAccountId == savings);
        var otherSide = x.Tx(savings, 2000, "2026-11-07");
        var other = x.Transactions.Single(t => t.Id == otherSide);
        x.Transactions[x.Transactions.IndexOf(other)] = new Budgeting.Api.Import.Ynab.YnabTransaction
        {
            Id = other.Id, AccountId = savings, Amount = other.Amount, Date = other.Date, Cleared = "cleared", Approved = true,
            TransferAccountId = cash, TransferTransactionId = line.Id, PayeeId = "tp-" + cash, Deleted = false,
        };
        var plan = Plan(x);
        AssertPlain(plan, id, "split-transfer-line");
        AssertPlain(plan, otherSide, "split-line-other-side");
    }

    private static void AssertPlain(ImportPlan plan, string id, string code)
    {
        var row = Created(plan, id);
        Assert.Equal((TransactionState.Uncleared, true, (CategoryRef?)null, (PlannedSide?)null), (row.State, row.NeedsApproval, row.Category, row.Transfer));
        Assert.Null(row.Splits);
        Assert.Contains(code, Codes(plan, id));
        AssertEveryRowPassesTheShapeRules(plan);
    }

    // ---------------------------------------------------------------- income and starting balances

    [Theory]
    [InlineData("creditCard")]
    [InlineData("mortgage")]
    public void Income_on_a_card_or_a_loan_lands_as_a_plain_row_and_is_listed(string type)
    {
        var x = new ExportBuilder();
        var account = x.Account("Not cash", type);
        var (inflow, _) = x.Internals();
        var id = x.Tx(account, 5000, payee: "Refund", categoryId: inflow);
        AssertPlain(Plan(x), id, "rule-IncomeNotOnCash");
    }

    [Fact]
    public void A_starting_balance_the_source_had_as_income_lands_with_neither_category_nor_income()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var start = x.Tx(cash, 100_000, "2026-01-01", payee: ImportPlanner.StartingBalancePayee, categoryId: inflow);
        x.Tx(cash, 5_000, "2026-02-01", payee: ImportPlanner.StartingBalancePayee, categoryId: inflow);
        var plan = Plan(x);
        var row = Created(plan, start);
        Assert.True(row.IsStartingBalance);
        Assert.Equal(((CategoryRef?)null, false, (PayeeRef?)null, TransactionState.Cleared), (row.Category, row.IsIncome, row.Payee, row.State));
        Assert.Single(plan.Creates, c => c.Row.IsStartingBalance);
    }

    // ---------------------------------------------------------------- targets

    [Fact]
    public void Each_target_that_has_an_equivalent_becomes_that_Needed()
    {
        var x = new ExportBuilder();
        var g = x.Group("Bills");
        x.Category(g, "Phone", goalType: "NEED", goalTargetCents: 6000, cadence: 1, frequency: 1, wholeAmount: false);
        x.Category(g, "Fuel", goalType: "NEED", goalTargetCents: 8000, cadence: 2, frequency: 1, wholeAmount: true);
        x.Category(g, "Gifts", goalType: "MF", goalTargetCents: 5000);
        var needs = Plan(x).Categories.ToDictionary(c => c.Name, c => c.Need);
        Assert.Equal(new PlannedNeed(NeedKind.Monthly, 6000, NeedMode.TopUp), needs["Phone"]);
        Assert.Equal(new PlannedNeed(NeedKind.Weekly, 8000, NeedMode.SetAside), needs["Fuel"]);
        Assert.Equal(new PlannedNeed(NeedKind.Monthly, 5000, NeedMode.SetAside), needs["Gifts"]);
    }

    [Fact]
    public void Every_target_without_an_equivalent_sets_nothing_and_is_listed_in_the_apps_own_words()
    {
        var x = new ExportBuilder();
        var g = x.Group("Goals");
        var ids = new[]
        {
            x.Category(g, "Emergency", goalType: "TB", goalTargetCents: 500_000),
            x.Category(g, "Holiday", goalType: "TBD", goalTargetCents: 300_000, goalDate: "2027-06-01"),
            x.Category(g, "Card debt", goalType: "DEBT", goalTargetCents: 20_000),
            x.Category(g, "Rego", goalType: "NEED", goalTargetCents: 90_000, cadence: 13, frequency: 1, wholeAmount: true),
            x.Category(g, "Fortnightly", goalType: "NEED", goalTargetCents: 1_000, cadence: 2, frequency: 2, wholeAmount: false),
        };
        var plan = Plan(x);
        Assert.All(plan.Categories, c => Assert.Null(c.Need));
        foreach (var id in ids) Assert.Contains("needed-not-brought", Codes(plan, id));
        Assert.Contains(plan.Items, i => i.Text.Contains("a balance to reach by a date of $3,000.00 by 2027-06-01"));
        AssertNoSourceTerms(plan);
    }

    /// <summary>The report never shows the source's field codes or product terms.</summary>
    internal static void AssertNoSourceTerms(ImportPlan plan)
    {
        string[] forbidden =
        [
            "goal", "TBD", "MF", "NEED", "DEBT", "cadence", "milliunit", "subtransaction", "Ready to Assign", "To be Budgeted",
            "Inflow", "_", "plan", "Plan", "flag", "server_knowledge", "on_budget", "categoryId", "amountCents",
        ];
        var texts = plan.Items.Select(i => i.Text).Concat(plan.Balances.SelectMany(b => b.Causes)).Concat(plan.Unbalanced.Select(u => u.Text));
        foreach (var text in texts)
            foreach (var term in forbidden)
                Assert.False(text.Contains(term, StringComparison.Ordinal), $"\"{term}\" in: {text}");
    }

    // ---------------------------------------------------------------- categories

    [Fact]
    public void A_category_the_export_does_not_list_becomes_a_hidden_removed_category_in_a_hidden_group()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Tx(cash, -1000, payee: "Shop", categoryId: "cat-vanished");
        var plan = Plan(x);
        var removed = Assert.Single(plan.Categories);
        Assert.Equal(("Removed category 1", true, "cat-vanished"), (removed.Name, removed.Hidden, removed.SourceId));
        var group = Assert.Single(plan.Groups);
        Assert.Equal((ImportPlanner.RemovedGroupName, ImportPlanner.RemovedGroupSourceId), (group.Name, group.SourceId));
    }

    [Fact]
    public void Card_and_loan_payment_categories_are_matched_one_to_one_by_name()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var card = x.Account("Visa", "creditCard");
        var loan = x.Account("Car Loan", "autoLoan");
        var payments = x.Group("Credit Card Payments", isInternal: true);
        var visa = x.Category(payments, "Visa", isInternal: true);
        var carLoan = x.Category(payments, "Car Loan", isInternal: true);
        var paid = x.Tx(cash, -500, payee: "Bank", categoryId: visa);
        x.Month("2026-11-01", (visa, 1000), (carLoan, 2000));
        var plan = Plan(x);
        Assert.Equal(CategoryRef.PaymentOf(card), Created(plan, paid).Category);
        Assert.Contains(plan.AllocationSets, a => a.Category == CategoryRef.PaymentOf(card) && a.AmountCents == 1000);
        Assert.Contains(plan.AllocationSets, a => a.Category == CategoryRef.PaymentOf(loan) && a.AmountCents == 2000);
        Assert.Empty(plan.Categories);
    }

    [Fact]
    public void An_internal_category_matching_two_cards_stops_the_plan()
    {
        var x = new ExportBuilder();
        x.Account("Visa", "creditCard");
        x.Account("Visa", "creditCard");
        x.Category(x.Group("Credit Card Payments", isInternal: true), "Visa", isInternal: true);
        Assert.Contains("more than one account", Stopped(x));
    }

    // An internal category that is not recognised no longer stops the plan: see ImportInternalCategoryTests.

    // ---------------------------------------------------------------- allocations

    [Fact]
    public void Each_months_allocation_comes_across_and_a_month_below_zero_is_listed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var food = x.Category(x.Group("Spending"), "Groceries");
        x.Tx(cash, 10_000, "2026-10-01", payee: "Employer", categoryId: inflow);
        x.Month("2026-10-01", (food, 15_000));
        x.Month("2026-11-01", (food, 0));
        var plan = Plan(x);
        var allocation = Assert.Single(plan.AllocationSets);
        Assert.Equal((202610, 15_000L), (allocation.Month, allocation.AmountCents));
        Assert.Contains("unallocated-below-zero", Codes(plan));
    }

    // ---------------------------------------------------------------- the plan hash

    private static ExportBuilder Household(long groceries = -4200, long allocation = 30_000)
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var card = x.Account("Visa", "creditCard", id: "acct-visa");
        var (inflow, _) = x.Internals();
        var food = x.Category(x.Group("Spending"), "Groceries", id: "cat-groceries");
        x.Tx(cash, 200_000, "2026-11-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, groceries, "2026-11-03", payee: "Grocer", categoryId: food, id: "tx-groceries");
        x.Transfer(cash, card, -1_000);
        x.Month("2026-11-01", (food, allocation));
        return x;
    }

    [Fact]
    public void The_plan_hash_is_the_same_for_two_plans_of_the_same_inputs_and_does_not_change_with_the_date()
    {
        var first = Plan(Household());
        var again = Plan(Household());
        Assert.Equal(first.PlanHash, again.PlanHash);

        var later = Empty();
        var moved = new ImportSnapshot
        {
            BudgetId = later.BudgetId, Budget = new Budgeting.Api.Budget.BudgetSnapshot
            {
                Today = Today.AddDays(40), Weekday = later.Budget.Weekday, Accounts = [], Groups = [], Categories = [], Allocations = [],
                Transactions = [], NeedRows = [], ScheduledItems = [],
            },
            PayeeNames = [], Tombstones = [],
        };
        Assert.Equal(first.PlanHash, Plan(Household(), snapshot: moved).PlanHash);
    }

    [Fact]
    public void The_plan_hash_changes_with_one_amount_one_allocation_or_the_allocation_option()
    {
        var baseline = Plan(Household()).PlanHash;
        Assert.NotEqual(baseline, Plan(Household(groceries: -4300)).PlanHash);
        Assert.NotEqual(baseline, Plan(Household(allocation: 30_100)).PlanHash);
        Assert.NotEqual(baseline, Plan(Household(), replaceAllocations: true).PlanHash);
    }

    /// <summary>SPEC 4.12: a planned row names its payee by an existing payee's id, found through any of its names, or as new by name.</summary>
    [Fact]
    public void A_source_payee_is_planned_as_the_payee_one_of_whose_names_it_is_or_as_new_and_the_plan_hash_covers_which()
    {
        var grocer = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
        var empty = Empty();
        var withName = new ImportSnapshot
        {
            BudgetId = empty.BudgetId, Budget = empty.Budget, Tombstones = [],
            PayeeNames = [new PayeeName { PayeeId = grocer, Name = "The Grocer", NormalisedName = "THE GROCER" }, new PayeeName { PayeeId = grocer, Name = "grocer", NormalisedName = "GROCER" }],
        };

        var plain = Plan(Household());
        var named = Plan(Household(), snapshot: withName);

        Assert.Equal(PayeeRef.New("Grocer"), Created(plain, "tx-groceries").Payee);
        Assert.Equal(PayeeRef.Existing(grocer), Created(named, "tx-groceries").Payee);
        Assert.Equal(PayeeRef.New("Employer"), Created(named, "tx-pay").Payee);
        Assert.NotEqual(plain.PlanHash, named.PlanHash);
    }

    /// <summary>
    /// Security review, 21 December 2026: a source name with a tab finds the payee stored under its cleaned name, and one stored
    /// before cleaning (its key holding the tab) by the same text, so a re-run makes no twin and lists nothing new.
    /// </summary>
    [Fact]
    public void A_source_payee_name_with_a_tab_is_planned_as_the_payee_stored_under_its_cleaned_or_its_old_key()
    {
        var grocer = Guid.Parse("00000000-0000-0000-0000-0000000000c2");
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var food = x.Category(x.Group("Spending"), "Groceries", id: "cat-groceries");
        x.Tx(cash, -4_200, "2026-11-03", payee: "Corner\tGrocer", categoryId: food, id: "tx-groceries");
        var empty = Empty();
        ImportSnapshot With(string name, string key) => new()
        {
            BudgetId = empty.BudgetId, Budget = empty.Budget, Tombstones = [],
            PayeeNames = [new PayeeName { PayeeId = grocer, Name = name, NormalisedName = key }],
        };

        Assert.Equal(PayeeRef.Existing(grocer), Created(Plan(x, snapshot: With("Corner Grocer", "CORNER GROCER")), "tx-groceries").Payee);
        Assert.Equal(PayeeRef.Existing(grocer), Created(Plan(x, snapshot: With("Corner\tGrocer", "CORNER\tGROCER")), "tx-groceries").Payee);
    }

    // ---------------------------------------------------------------- every shape

    [Fact]
    public void Every_row_shape_the_planner_produces_is_accepted_by_the_shape_rules_in_import_mode()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var savings = x.Account("Savings", "savings");
        var card = x.Account("Visa", "creditCard");
        var card2 = x.Account("Amex", "creditCard");
        var loan = x.Account("Car Loan", "autoLoan");
        var shares = x.Account("Shares", "otherAsset", onBudget: false);
        var (inflow, uncategorised) = x.Internals();
        var payments = x.Group("Credit Card Payments", isInternal: true);
        var visaPayment = x.Category(payments, "Visa", isInternal: true);
        var g = x.Group("Spending");
        var food = x.Category(g, "Groceries");
        var fun = x.Category(g, "Fun");

        x.Tx(cash, 500_000, "2026-01-01", payee: ImportPlanner.StartingBalancePayee, categoryId: inflow);
        x.Tx(card, -20_000, "2026-01-01", payee: ImportPlanner.StartingBalancePayee, cleared: "reconciled");
        x.Tx(cash, 300_000, payee: "Employer", categoryId: inflow);
        x.Tx(cash, -4_200, payee: "Grocer", categoryId: food, cleared: "reconciled");
        x.Tx(cash, -100, payee: "Grocer", categoryId: uncategorised);
        x.Tx(cash, -100, payee: "Grocer", categoryId: food, approved: false);
        x.Tx(card, -2_000, payee: "Cinema", categoryId: fun);
        x.Tx(card, -2_000, payee: "Odd", categoryId: visaPayment);
        x.Tx(card, 1_000, payee: "Refund", categoryId: inflow);
        x.Tx(loan, 1_000, payee: "Odd", categoryId: inflow);
        x.Tx(cash, -500, payee: "Bank", categoryId: visaPayment);
        x.Split(cash, -9_000, "2026-11-07", "Big Shop", (food, -6_000, null), (fun, -3_000, null));
        x.Split(card, -9_000, "2026-11-07", "Big Shop", (food, -6_000, null), (visaPayment, -3_000, null));
        x.Split(cash, -1_000, "2026-11-07", "Shop", (food, -3_000, null), (inflow, 2_000, null));
        x.Transfer(cash, savings, -50_000);
        x.Transfer(cash, card, -10_000);
        x.Transfer(card, card2, -5_000);
        x.Transfer(loan, cash, 60_000, toCategoryId: fun, toCleared: "cleared");
        x.Transfer(cash, loan, -60_000, toCleared: "cleared");
        x.Transfer(card, loan, -1_000);
        x.Transfer(cash, shares, -1_000, categoryId: fun);
        x.Transfer(card, shares, -1_000);
        x.Transfer(cash, savings, -1_000, categoryId: food);
        var plan = Plan(x);
        Assert.True(plan.Creates.Count > 15);
        AssertEveryRowPassesTheShapeRules(plan);
        AssertNoSourceTerms(plan);
    }
}
