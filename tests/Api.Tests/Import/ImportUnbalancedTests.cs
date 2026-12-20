using Budgeting.Api.Accounts;
using Budgeting.Api.Import;
using static Budgeting.Api.Tests.Import.PlannerKit;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// An account whose transactions do not add up to the source's balance (SPEC 4.11, "Checking the export"): a warning the
/// owner sees in the preview, not a stop. Nothing is invented to close the gap; the balance here is what its transactions
/// add up to. Every name and figure is invented.
/// </summary>
public class ImportUnbalancedTests
{
    /// <summary>A cash account and a home loan whose source balance includes $95.00 its transactions do not.</summary>
    internal static (ExportBuilder X, string Cash, string Loan) LoanWithGap()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var loan = x.Account("Home Loan", "mortgage", id: "acct-home-loan");
        var (inflow, _) = x.Internals();
        var repayments = x.Category(x.Group("Bills"), "Repayments");
        x.Tx(cash, 500_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName, categoryId: inflow);
        x.Tx(loan, -2_000_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Transfer(loan, cash, 60_000, "2026-11-12", toCategoryId: repayments, fromCleared: "cleared", toCleared: "cleared");
        x.Balance(loan, -1_949_500);
        return (x, cash, loan);
    }

    [Fact]
    public void A_loan_whose_transactions_do_not_add_up_to_its_balance_is_planned_with_a_warning_and_no_balancing_row()
    {
        var (x, _, loan) = LoanWithGap();

        var plan = Plan(x);

        var line = Assert.Single(plan.Unbalanced);
        Assert.Equal((loan, "Home Loan", -1_940_000L, -1_949_500L, -9_500L, 0, (string?)null, -1_940_000L),
            (line.AccountId, line.Account, line.TransactionsCents, line.SourceCents, line.DifferenceCents, line.Unapproved, line.MatchesPart, line.HereCents));
        Assert.Equal(
            "Home Loan's transactions add up to -$19,400.00, but YNAB shows -$19,495.00: $95.00 apart. It will be brought across as its "
            + "transactions stand, so its balance here will be -$19,400.00. Reconcile it after the import to correct the difference." + ImportPlanner.LoanInterestNote,
            line.Text);
        Assert.Contains(plan.Accounts, a => a.SourceId == loan);
        // Nothing invented: every row planned on the loan is a source transaction.
        Assert.All(plan.Creates.Select(c => c.Row), r => Assert.StartsWith(ImportPlanner.ImportIdPrefix, r.ImportId));
        Assert.Equal(-1_940_000L, plan.Creates.Select(c => c.Row).Where(r => r.Account.SourceId == loan).Sum(r => r.AmountCents)
            - plan.Creates.Select(c => c.Row).Where(r => r.Transfer?.Account.SourceId == loan).Sum(r => r.AmountCents));
        var balance = plan.Balances.Single(b => b.Account == "Home Loan");
        Assert.Equal((-1_940_000L, -1_949_500L), (balance.HereCents, balance.SourceCents));
        Assert.Equal(["its transactions in YNAB add up to -$19,400.00, not its balance there"], balance.Causes);
        Assert.DoesNotContain(Codes(plan, loan), c => c == "account-left-open");
        ImportPlannerTests.AssertNoSourceTerms(plan);
        AssertEveryRowPassesTheShapeRules(plan);
    }

    private static ExportBuilder Incomplete(long? cleared, long? uncleared)
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var (inflow, _) = x.Internals();
        x.Tx(cash, 2_500, payee: "Employer", categoryId: inflow, approved: false);
        x.Tx(cash, 1_000, payee: "Employer", categoryId: inflow);
        x.Balance(cash, 4_000);
        if (cleared is not null || uncleared is not null) x.BalanceParts(cash, cleared, uncleared);
        return x;
    }

    [Theory]
    [InlineData(3_500L, 500L, "cleared", " They add up to its cleared balance instead.")]
    [InlineData(500L, 3_500L, "uncleared", " They add up to its uncleared balance instead.")]
    [InlineData(null, null, null, "")]
    public void The_warning_gives_the_figures_the_rows_waiting_for_approval_and_which_part_of_the_balance_they_match(
        long? cleared, long? uncleared, string? part, string which)
    {
        var line = Assert.Single(Plan(Incomplete(cleared, uncleared)).Unbalanced);

        Assert.Equal(("acct-everyday", 3_500L, 4_000L, 500L, 1, part), (line.AccountId, line.TransactionsCents, line.SourceCents, line.DifferenceCents, line.Unapproved, line.MatchesPart));
        Assert.Equal(
            "Everyday's transactions add up to $35.00, but YNAB shows $40.00: $5.00 apart. It will be brought across as its transactions stand, "
            + "so its balance here will be $35.00. Reconcile it after the import to correct the difference. 1 of its transactions is not yet approved."
            + which,
            line.Text);
    }

    [Fact]
    public void A_closed_account_whose_source_balance_is_zero_but_whose_transactions_are_not_is_left_open_and_listed()
    {
        var x = new ExportBuilder();
        var old = x.Account("Old Loan", "personalLoan", closed: true, id: "acct-old-loan");
        x.Tx(old, -1_240, "2026-02-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Balance(old, 0);

        var plan = Plan(x);

        Assert.False(plan.Accounts.Single(a => a.SourceId == old).CloseAfter);
        Assert.Equal("Old Loan is closed in YNAB but its balance here is -$12.40, where YNAB shows $0.00, so it was left open.",
            plan.Items.Single(i => i.Code == "account-left-open" && i.SourceId == old).Text);
        Assert.Equal(-1_240L, Assert.Single(plan.Unbalanced).TransactionsCents);
    }

    [Fact]
    public void A_closed_account_whose_transactions_add_up_to_zero_is_closed_whatever_the_source_balance()
    {
        var x = new ExportBuilder();
        var old = x.Account("Old Loan", "personalLoan", closed: true, id: "acct-old-loan");
        x.Tx(old, -1_240, "2026-02-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Tx(old, 1_240, "2026-03-01", payee: "Final payment");
        x.Balance(old, -310);

        var plan = Plan(x);

        Assert.True(plan.Accounts.Single(a => a.SourceId == old).CloseAfter);
        Assert.DoesNotContain("account-left-open", Codes(plan, old));
        var line = Assert.Single(plan.Unbalanced);
        Assert.Equal((0L, -310L), (line.TransactionsCents, line.SourceCents));
        // It is closed by the import, which a reconcile would then refuse: nothing to correct.
        Assert.Equal(
            "Old Loan's transactions add up to $0.00, but YNAB shows -$3.10: $3.10 apart. It will be brought across as its transactions stand, "
            + "at $0.00, and closed; nothing needs correcting." + ImportPlanner.LoanInterestNote,
            line.Text);
        Assert.Equal(
            "Old Loan's transactions add up to $0.00, but YNAB shows -$3.10: $3.10 apart. It was brought across as its transactions stand, "
            + "at $0.00, and closed; nothing needs correcting." + ImportPlanner.LoanInterestNote,
            line.AppliedText);
    }

    [Fact]
    public void An_open_account_that_does_not_add_up_says_so_in_the_past_tense_once_applied()
    {
        var (x, _, _) = LoanWithGap();
        var plan = Plan(x);

        Assert.Equal(
            "Home Loan's transactions add up to -$19,400.00, but YNAB shows -$19,495.00: $95.00 apart. It was brought across as its "
            + "transactions stand, so its balance here is -$19,400.00. Reconcile it to correct the difference." + ImportPlanner.LoanInterestNote,
            Assert.Single(ImportReport.From(plan, applied: true).Unbalanced).Text);
        Assert.StartsWith("Home Loan's", Assert.Single(ImportReport.From(plan, applied: false).Unbalanced).Text);
        Assert.Contains("It will be brought across", Assert.Single(ImportReport.From(plan, applied: false).Unbalanced).Text);
    }

    [Fact]
    public void A_closed_account_left_open_whose_balance_here_is_the_source_balance_says_only_its_balance()
    {
        var x = new ExportBuilder();
        var old = x.Account("Old Savings", "savings", closed: true, id: "acct-old-savings");
        var (inflow, _) = x.Internals();
        x.Tx(old, 1_240, "2026-02-01", payee: ExportBuilder.StartingBalancePayeeName, categoryId: inflow);

        Assert.Equal("Old Savings is closed in YNAB but its balance is $12.40, so it was left open.",
            Plan(x).Items.Single(i => i.Code == "account-left-open").Text);
    }

    [Fact]
    public void A_tracking_account_whose_transactions_do_not_add_up_is_valued_at_the_source_balance_and_says_so()
    {
        var x = new ExportBuilder();
        var house = x.Account("House", "otherAsset", onBudget: false, id: "acct-house");
        x.Tx(house, 60_000_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Balance(house, 62_000_000);

        var plan = Plan(x);

        Assert.Equal(62_000_000L, plan.Accounts.Single(a => a.SourceId == house).ValuationCents);
        var line = Assert.Single(plan.Unbalanced);
        Assert.Equal(62_000_000L, line.HereCents);
        Assert.Equal(
            "House's transactions add up to $600,000.00, but YNAB shows $620,000.00: $20,000.00 apart. It is a tracking account, so its "
            + "balance here is a valuation of $620,000.00, YNAB's figure, and nothing needs correcting.",
            line.Text);
    }

    [Fact]
    public void Several_accounts_that_do_not_add_up_are_each_listed_by_name()
    {
        var (x, cash, loan) = LoanWithGap();
        var personal = x.Account("Bike Loan", "personalLoan", closed: true, id: "acct-bike-loan");
        x.Tx(personal, -80_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Transfer(personal, cash, 80_000, "2026-06-01");
        x.Balance(personal, -700);

        var plan = Plan(x);

        Assert.Equal([(personal, "Bike Loan"), (loan, "Home Loan")], plan.Unbalanced.Select(u => (u.AccountId, u.Account)));
        Assert.True(plan.Accounts.Single(a => a.SourceId == personal).CloseAfter);
        Assert.DoesNotContain(plan.Unbalanced, u => u.AccountId == cash);
    }

    [Fact]
    public void An_account_that_adds_up_is_not_listed()
    {
        var x = ExportBuilder.Household();
        Assert.Empty(Plan(x).Unbalanced);
    }

    [Fact]
    public void The_plan_hash_changes_when_the_gap_changes_and_when_one_appears()
    {
        var (x, _, loan) = LoanWithGap();
        var withGap = Plan(x).PlanHash;
        x.Balance(loan, -1_949_600);
        var widerGap = Plan(x).PlanHash;
        x.Balance(loan, -1_940_000);
        var noGap = Plan(x).PlanHash;

        Assert.Equal(3, new[] { withGap, widerGap, noGap }.Distinct().Count());
        x.Balance(loan, -1_949_500);
        Assert.Equal(withGap, Plan(x).PlanHash);
    }

    // ---------------------------------------------------------------- the one stop that remains

    [Fact]
    public void An_account_with_a_balance_and_no_transactions_at_all_stops_the_plan()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Balance(cash, 12_345);

        Assert.Equal(
            "The import was stopped: Everyday has a balance of $123.45 in YNAB but the export holds none of its transactions, "
            + "so the export is incomplete. Nothing was imported.",
            Stopped(x));
    }

    [Fact]
    public void A_tracking_account_with_a_balance_and_no_transactions_and_an_empty_account_at_zero_do_not_stop()
    {
        var x = new ExportBuilder();
        var house = x.Account("House", "otherAsset", onBudget: false);
        x.Balance(house, 50_000_000);
        x.Account("Empty Savings", "savings");

        var plan = Plan(x);

        Assert.Equal(2, plan.Accounts.Count);
        Assert.Equal(50_000_000L, plan.Accounts.Single(a => a.SourceId == house).ValuationCents);
        // The tracking account is listed, saying its valuation is the source's figure; the empty one adds up.
        Assert.Equal((house, 50_000_000L), Assert.Single(plan.Unbalanced) is var l ? (l.AccountId, l.HereCents) : default);
    }
}
