using Budgeting.Api.Accounts;
using Budgeting.Api.Import;
using Budgeting.Api.Infrastructure;
using TransactionStateOf = Budgeting.Api.Transactions.TransactionState;
using static Budgeting.Api.Tests.Import.PlannerKit;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// Choosing a source category as a new loan's or card's payment category (SPEC 4.11, "Choosing a payment category"), pure,
/// with invented exports.
/// </summary>
public class ImportPaymentChoiceTests
{
    /// <summary>
    /// A loan repaid through the owner's own category (alone in its group, with a monthly amount), a card with no payment
    /// category named like it and a hidden category used to fund it, and a category in the payment group that matches
    /// nothing.
    /// </summary>
    internal static ExportBuilder LoanAndCard()
    {
        var x = new ExportBuilder();
        var (inflow, _) = x.Internals();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var loan = x.Account("Car Loan", "autoLoan", id: "acct-car");
        var card = x.Account("Bluecard", "creditCard", id: "acct-bluecard");
        x.Category(x.Group("Credit Card Payments", isInternal: true, id: "grp-payments"), "Old Mastercard", id: "cat-old-mastercard");
        var rent = x.Category(x.Group("Home", isInternal: true, id: "grp-home"), "Rent", id: "cat-rent");
        var repayments = x.Category(x.Group("Loans", isInternal: true, id: "grp-loans"), "Car Repayments", goalType: "NEED", goalTargetCents: 60_000,
            cadence: 1, frequency: 1, wholeAmount: false, balanceCents: 99_999, id: "cat-car-repayments");
        var cards = x.Group("Cards", isInternal: true, id: "grp-cards");
        var cardFund = x.Category(cards, "Card Fund", hidden: true, id: "cat-card-fund");
        x.Category(cards, "Spare", id: "cat-spare");

        x.Tx(loan, -2_000_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName, cleared: "reconciled", id: "tx-loan-start");
        x.Tx(cash, 800_000, "2026-09-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -150_000, "2026-09-02", payee: "Landlord", categoryId: rent, id: "tx-rent");
        x.Transfer(loan, cash, 60_000, "2026-09-12", toCategoryId: repayments, fromCleared: "cleared", toCleared: "cleared");
        x.Transfer(loan, cash, 60_000, "2026-10-12", toCategoryId: repayments, fromCleared: "cleared", toCleared: "cleared");
        x.Tx(cash, -500, "2026-10-15", payee: "Bank", categoryId: repayments, id: "tx-fee");
        x.Tx(card, -5_000, "2026-10-10", payee: "Grocer", categoryId: cardFund, id: "tx-card-spend");
        x.Tx(cash, -1_000, "2026-10-11", payee: "Shop", categoryId: cardFund, id: "tx-cash-cardfund");
        x.Transfer(cash, card, -5_000, "2026-10-20");
        x.Month("2026-09-01", (repayments, 60_000), (rent, 150_000), (cardFund, 2_000));
        x.Month("2026-10-01", (repayments, 60_000));
        return x;
    }

    internal static PaymentCategoryChoice[] Choose(params (string Account, string Category)[] choices) =>
        choices.Select(c => new PaymentCategoryChoice(c.Account, c.Category)).ToArray();

    private static readonly PaymentCategoryChoice[] LoanChoice = Choose(("acct-car", "cat-car-repayments"));

    private static List<string> RepaymentCashLegs(ExportBuilder x) =>
        x.Transactions.Where(t => t.AccountId == "acct-everyday" && t.TransferAccountId == "acct-car").OrderBy(t => t.Date).Select(t => t.Id!).ToList();

    [Fact]
    public void With_no_choice_the_plan_and_its_hash_are_as_without_the_option()
    {
        var x = LoanAndCard();
        var without = ImportPlanner.Plan(x.Build(), Empty(), new ImportOptions(false));
        var empty = Plan(x, choices: []);
        Assert.Equal(without.PlanHash, empty.PlanHash);
        Assert.Equal(without.Items, empty.Items);
        Assert.All(without.Accounts, a => Assert.Null(a.PaymentCategorySourceId));
        Assert.Equal("cat-car-repayments", Created(without, "tx-fee").Category!.SourceId);
    }

    [Fact]
    public void A_loan_with_a_chosen_category_takes_its_rows_and_allocations_on_its_payment_category_and_nothing_ordinary_is_made_for_it()
    {
        var x = LoanAndCard();
        var plan = Plan(x, choices: LoanChoice);
        var loanPay = CategoryRef.PaymentOf("acct-car");

        Assert.Equal("cat-car-repayments", plan.Accounts.Single(a => a.SourceId == "acct-car").PaymentCategorySourceId);
        Assert.Null(plan.Accounts.Single(a => a.SourceId == "acct-bluecard").PaymentCategorySourceId);
        Assert.DoesNotContain(plan.Categories, c => c.SourceId == "cat-car-repayments");
        Assert.DoesNotContain(plan.Groups, g => g.SourceId == "grp-loans");
        Assert.Contains(plan.Groups, g => g.SourceId == "grp-home");

        // A cash row and the cash leg of each cash-to-loan transfer take the loan's payment category.
        Assert.Equal((loanPay, TransactionStateOf.Cleared), (Created(plan, "tx-fee").Category, Created(plan, "tx-fee").State));
        foreach (var leg in RepaymentCashLegs(x))
        {
            var row = Created(plan, leg);
            Assert.NotNull(row.Transfer);
            Assert.Equal(loanPay, row.Category);
        }
        Assert.Equal([(202609, 60_000L), (202610, 60_000L)], plan.AllocationSets.Where(a => a.Category == loanPay).Select(a => (a.Month, a.AmountCents)));
        Assert.DoesNotContain(plan.AllocationSets, a => a.Category.SourceId == "cat-car-repayments");

        // One Available line, under the payment category's name.
        var line = Assert.Single(plan.Available, l => l.Category == "Car Loan");
        Assert.Equal(99_999, line.SourceCents);
        Assert.DoesNotContain(plan.Available, l => l.Category == "Car Repayments");
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));
        AssertEveryRowPassesTheShapeRules(plan);
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void A_monthly_amount_on_the_chosen_category_is_listed_in_plain_words_and_no_needed_is_planned()
    {
        var plan = Plan(LoanAndCard(), choices: LoanChoice);

        Assert.DoesNotContain(plan.Categories, c => c.Need is not null && c.SourceId == "cat-car-repayments");
        Assert.All(plan.Categories, c => Assert.Null(c.Need));
        var item = Assert.Single(plan.Items, i => i.Code == "needed-on-payment-category");
        Assert.Equal(("cat-car-repayments",
            "Car Repayments had a monthly amount of $600.00 in YNAB. It is Car Loan's payment category here, so it has no Needed; "
            + "for a loan, the repayment becomes the Needed when you enter its terms."), (item.SourceId, item.Text));
        Assert.DoesNotContain(plan.Items, i => i.Code == "needed-not-brought");
    }

    [Fact]
    public void The_pairing_item_says_the_owner_chose_it_and_the_loan_item_says_where_its_repayments_went()
    {
        var plan = Plan(LoanAndCard(), choices: LoanChoice);

        var pairing = Assert.Single(plan.Items, i => i.Code == "account-payment-category-matched");
        Assert.Equal(("cat-car-repayments", "You chose the category Car Repayments in YNAB as the payment category for the loan Car Loan."),
            (pairing.SourceId, pairing.Text));
        Assert.Equal("Car Loan was brought across as a loan with no terms. Enter its rate and repayment. "
            + "Its repayments came across in its payment category, from Car Repayments in YNAB." + " When you enter its terms, set the next repayment date to the next one due: repayments already made are not matched to earlier dates.",
            Assert.Single(plan.Items, i => i.Code == "loan-without-terms").Text);
        Assert.Equal("acct-bluecard", Assert.Single(plan.Items, i => i.Code == "account-payment-category-unmatched").SourceId);
    }

    [Fact]
    public void With_no_choice_the_loan_item_keeps_its_words()
    {
        var plan = Plan(LoanAndCard());
        Assert.Equal("Car Loan was brought across as a loan with no terms. Enter its rate and repayment. Its repayments came across in the "
            + "categories YNAB had for them, and the loan's own payment category here starts empty." + " When you enter its terms, set the next repayment date to the next one due: repayments already made are not matched to earlier dates.", Assert.Single(plan.Items, i => i.Code == "loan-without-terms").Text);
        Assert.DoesNotContain(plan.Items, i => i.Code == "account-payment-category-matched");
    }

    [Fact]
    public void A_card_with_a_chosen_hidden_category_lands_card_spending_on_it_plain_and_cash_spending_categorised()
    {
        var plan = Plan(LoanAndCard(), choices: Choose(("acct-bluecard", "cat-card-fund")));
        var cardPay = CategoryRef.PaymentOf("acct-bluecard");

        Assert.Equal("cat-card-fund", plan.Accounts.Single(a => a.SourceId == "acct-bluecard").PaymentCategorySourceId);
        var spend = Created(plan, "tx-card-spend");
        Assert.Equal(((CategoryRef?)null, TransactionStateOf.Uncleared, true), (spend.Category, spend.State, spend.NeedsApproval));
        Assert.Contains("rule-PaymentCategoryOnCard", Codes(plan, "tx-card-spend"));
        Assert.Equal(cardPay, Created(plan, "tx-cash-cardfund").Category);
        Assert.Equal([(202609, 2_000L)], plan.AllocationSets.Where(a => a.Category == cardPay).Select(a => (a.Month, a.AmountCents)));
        Assert.DoesNotContain(plan.Categories, c => c.SourceId == "cat-card-fund");
        Assert.Contains(plan.Groups, g => g.SourceId == "grp-cards");
        Assert.DoesNotContain(plan.Items, i => i.Code == "account-payment-category-unmatched");
        Assert.Equal("You chose the category Card Fund in YNAB as the payment category for the card Bluecard.",
            Assert.Single(plan.Items, i => i.Code == "account-payment-category-matched").Text);
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));
        AssertEveryRowPassesTheShapeRules(plan);
    }

    [Fact]
    public void Two_choices_and_a_pairing_by_name_are_listed_in_one_item()
    {
        var x = LoanAndCard();
        x.Account("Greencard", "creditCard", id: "acct-greencard");
        x.Category("grp-payments", "Greencard", id: "cat-greencard");
        var plan = Plan(x, choices: Choose(("acct-car", "cat-car-repayments"), ("acct-bluecard", "cat-card-fund")));

        var item = Assert.Single(plan.Items, i => i.Code == "account-payment-category-matched");
        Assert.Equal("These categories in YNAB were taken as payment categories: Car Repayments for the loan Car Loan (you chose it); "
            + "Card Fund for the card Bluecard (you chose it); Greencard for the card Greencard.", item.Text);
        Assert.Equal("cat-car-repayments,cat-card-fund,cat-greencard", item.SourceId);
    }

    [Fact]
    public void The_report_offers_every_new_card_or_loan_no_category_matched_and_every_category_it_would_create()
    {
        var x = LoanAndCard();
        x.Account("Greencard", "creditCard", id: "acct-greencard");
        x.Category("grp-payments", "Greencard", id: "cat-greencard");
        x.Account("House", "otherAsset", onBudget: false, id: "acct-house");

        var plan = Plan(x, choices: LoanChoice);

        Assert.Equal([new PaymentChoiceLine("acct-car", "Car Loan", "loan", "cat-car-repayments"), new PaymentChoiceLine("acct-bluecard", "Bluecard", "card", null)],
            plan.PaymentChoices);
        Assert.Equal([
            new PaymentCandidate("cat-old-mastercard", "Old Mastercard", "Credit Card Payments", false),
            new PaymentCandidate("cat-rent", "Rent", "Home", false),
            new PaymentCandidate("cat-car-repayments", "Car Repayments", "Loans", false),
            new PaymentCandidate("cat-card-fund", "Card Fund", "Cards", true),
            new PaymentCandidate("cat-spare", "Spare", "Cards", false),
        ], plan.PaymentCandidates);
    }

    [Fact]
    public void An_export_with_no_new_card_or_loan_offers_nothing()
    {
        var x = new ExportBuilder();
        var (inflow, _) = x.Internals();
        var cash = x.Account("Everyday");
        x.Category(x.Group("Home"), "Rent");
        x.Tx(cash, 100, payee: "Employer", categoryId: inflow);
        var plan = Plan(x);
        Assert.Empty(plan.PaymentChoices);
        Assert.Empty(plan.PaymentCandidates);
    }

    [Fact]
    public void Choosing_a_category_in_the_payment_group_that_matched_nothing_drops_its_unmatched_note()
    {
        var plan = Plan(LoanAndCard(), choices: Choose(("acct-bluecard", "cat-old-mastercard")));
        Assert.DoesNotContain(Codes(plan, "cat-old-mastercard"), c => c == "account-payment-category-without-account");
        Assert.DoesNotContain(plan.Groups, g => g.SourceId == "grp-payments");
    }

    [Fact]
    public void The_plan_hash_differs_between_no_choice_a_choice_and_another_choice()
    {
        var none = Plan(LoanAndCard()).PlanHash;
        var one = Plan(LoanAndCard(), choices: LoanChoice).PlanHash;
        var other = Plan(LoanAndCard(), choices: Choose(("acct-car", "cat-rent"))).PlanHash;
        Assert.Equal(one, Plan(LoanAndCard(), choices: LoanChoice).PlanHash);
        Assert.NotEqual(none, one);
        Assert.NotEqual(one, other);
        Assert.NotEqual(none, other);
    }

    [Fact]
    public void A_candidate_whose_group_is_gone_is_reported_as_it_will_be_here_hidden_in_the_removed_group()
    {
        var x = LoanAndCard();
        x.Category("grp-gone", "Odd Jobs", id: "cat-odd-jobs");
        var plan = Plan(x);
        Assert.Equal(new PaymentCandidate("cat-odd-jobs", "Odd Jobs", ImportPlanner.RemovedGroupName, true),
            plan.PaymentCandidates.Single(c => c.CategoryId == "cat-odd-jobs"));
        Assert.True(plan.Categories.Single(c => c.SourceId == "cat-odd-jobs").Hidden);
    }

    /// <summary>
    /// A category id that transactions use but the export does not list is created as a hidden "Removed category"; it is
    /// offered as a payment category as every other category that would be created is, under the name it would have, and
    /// once chosen its rows go to the card's payment category and no Removed category is made for it.
    /// </summary>
    [Fact]
    public void A_category_id_the_transactions_use_but_the_export_does_not_list_is_offered_and_may_be_chosen()
    {
        var x = LoanAndCard();
        x.Tx("acct-everyday", -2_000, "2026-10-21", payee: "Card Company", categoryId: "cat-vanished", id: "tx-vanished");

        var offered = Plan(x);
        Assert.Equal(new PaymentCandidate("cat-vanished", "Removed category 1", ImportPlanner.RemovedGroupName, true),
            offered.PaymentCandidates.Single(c => c.CategoryId == "cat-vanished"));
        Assert.Equal(("Removed category 1", true), offered.Categories.Single(c => c.SourceId == "cat-vanished") is var made ? (made.Name, made.Hidden) : default);

        var chosen = Plan(x, choices: Choose(("acct-bluecard", "cat-vanished")));
        Assert.Equal("cat-vanished", chosen.Accounts.Single(a => a.SourceId == "acct-bluecard").PaymentCategorySourceId);
        Assert.DoesNotContain(chosen.Categories, c => c.SourceId == "cat-vanished");
        Assert.Equal(CategoryRef.PaymentOf("acct-bluecard"), Created(chosen, "tx-vanished").Category);
        Assert.Contains(chosen.PaymentChoices, c => c.AccountId == "acct-bluecard" && c.CategoryId == "cat-vanished");
    }

    /// <summary>
    /// Guards the plan hash of an export with no choice: a choice is added to an account's line only when one is made, so
    /// with none the hash must stay what it was before choices existed. If this literal changes, every preview made before
    /// the change would be answered plan-changed: change it only on purpose, with the importer's version.
    /// </summary>
    [Fact]
    public void The_plan_hash_of_a_fixed_export_with_no_choice_is_a_known_value()
    {
        Assert.Equal("db9283c369d2b8f720b7106757be3f8a9b52dc3495da6f6c3cb6d45226317b7d", Plan(LoanAndCard()).PlanHash);
    }

    // ---------------------------------------------------------------- refusals

    public static TheoryData<string, string, string> Refused => new()
    {
        { "an account not in the export", "acct-nowhere", "cat-rent" },
        { "a cash account", "acct-everyday", "cat-rent" },
        { "a tracking account", "acct-house", "cat-rent" },
        { "a loan a category matched by name", "acct-matched-loan", "cat-rent" },
        { "the inflow category", "acct-car", "INFLOW" },
        { "the uncategorised category", "acct-car", "UNCATEGORISED" },
        { "a category treated as uncategorised", "acct-car", "cat-odd-own" },
        { "a payment category matched by name", "acct-car", "cat-matched-loan" },
        { "a category the export does not list", "acct-car", "cat-nowhere" },
        { "an id of the wrong shape", "acct-car", "cat rent!" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_choice_the_report_does_not_offer_is_refused_with_nothing_planned(string what, string account, string category)
    {
        var x = LoanAndCard();
        var (inflow, uncategorised) = x.Internals();
        x.Account("House", "otherAsset", onBudget: false, id: "acct-house");
        x.Account("Boat Loan", "personalLoan", id: "acct-matched-loan");
        x.Category("grp-payments", "Boat Loan", id: "cat-matched-loan");
        // A second category the source marks as its own, besides the inflow one by name: treated as uncategorised.
        x.Category(x.Groups.Single(g => g.Name == "Internal Master Category").Id!, "Deferred Income", isInternal: true, id: "cat-odd-own");
        category = category switch { "INFLOW" => inflow, "UNCATEGORISED" => uncategorised, _ => category };

        var problem = Assert.Throws<ApiProblem>(() => Plan(x, choices: Choose((account, category))));
        Assert.Equal((400, ImportPlanner.ChoiceRefused, ImportPlanner.ChoiceRefusedCode), (problem.Status, problem.Message, problem.Code));
        Assert.NotEmpty(what);
    }

    [Fact]
    public void The_same_account_twice_or_the_same_category_twice_is_refused()
    {
        foreach (var choices in new[]
                 {
                     Choose(("acct-car", "cat-car-repayments"), ("acct-car", "cat-rent")),
                     Choose(("acct-car", "cat-car-repayments"), ("acct-bluecard", "cat-car-repayments")),
                     [new PaymentCategoryChoice(null, "cat-rent")],
                     [new PaymentCategoryChoice("acct-car", null)],
                 })
        {
            var problem = Assert.Throws<ApiProblem>(() => Plan(LoanAndCard(), choices: choices));
            Assert.Equal((400, ImportPlanner.ChoiceRefused, ImportPlanner.ChoiceRefusedCode), (problem.Status, problem.Message, problem.Code));
        }
    }
}
