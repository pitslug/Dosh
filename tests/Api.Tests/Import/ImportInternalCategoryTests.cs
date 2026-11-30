using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using TransactionStateOf = Budgeting.Api.Transactions.TransactionState;
using static Budgeting.Api.Tests.Import.PlannerKit;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// How categories are recognised and brought across (SPEC 4.11, "Groups and categories"), pure, with invented exports.
/// The group-level own-use flag is set on every group in real exports and is ignored; only a category's own flag marks the
/// source's system categories.
/// </summary>
public class ImportInternalCategoryTests
{
    /// <summary>
    /// The owner's case, shaped like real data with invented names: every group flagged as the source's own; the inflow and
    /// uncategorised categories flagged themselves; a card's payment category named as the card and not flagged; a loan
    /// repaid from cash through an ordinary category on the cash leg (one repayment uncategorised); ordinary groups holding
    /// visible, hidden and never-used categories, one hidden one with transactions and allocations.
    /// </summary>
    internal static ExportBuilder RealShape()
    {
        var x = new ExportBuilder();
        var (inflow, _) = x.Internals();
        foreach (var g in x.Groups) Assert.True(g.Internal);
        var cash = x.Account("Everyday", id: "acct-everyday");
        var card = x.Account("Bluecard", "creditCard", id: "acct-bluecard");
        var loan = x.Account("Car Loan", "autoLoan", id: "acct-car");
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true, id: "grp-payments"), "Bluecard", id: "cat-bluecard");
        var home = x.Group("Home", isInternal: true, id: "grp-home");
        var rent = x.Category(home, "Rent", id: "cat-rent");
        var gym = x.Category(home, "Old Gym", hidden: true, id: "cat-gym");
        var repayments = x.Category(home, "Car Repayments", id: "cat-car-repayments");
        x.Category(home, "Old Phone", hidden: true, id: "cat-phone");
        var daily = x.Group("Daily", isInternal: true, id: "grp-daily");
        var food = x.Category(daily, "Food", goalType: "MF", goalTargetCents: 20_000, id: "cat-food");
        x.Category(daily, "Treats", id: "cat-treats");
        x.Category(daily, "Old Takeaway", hidden: true, id: "cat-takeaway");
        var saving = x.Group("Saving", isInternal: true, id: "grp-saving");
        x.Category(saving, "Holiday", hidden: true, id: "cat-holiday");
        var rainy = x.Category(saving, "Rainy Day", id: "cat-rainy");

        x.Tx(loan, -2_000_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName, cleared: "reconciled", id: "tx-loan-start");
        x.Tx(cash, 800_000, "2026-09-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -150_000, "2026-09-02", payee: "Landlord", categoryId: rent, id: "tx-rent");
        x.Tx(cash, -2_000, "2026-09-03", payee: "Gym", categoryId: gym, id: "tx-gym");
        x.Tx(cash, -1_500, "2026-10-03", payee: "Gym", categoryId: gym, id: "tx-gym-2");
        x.Split(cash, -9_000, "2026-09-07", "Big Shop", (food, -6_000, null), (rent, -3_000, null));
        x.Tx(card, -5_000, "2026-09-10", payee: "Grocer", categoryId: food, id: "tx-card-food");
        x.Transfer(cash, card, -5_000, "2026-09-20");
        foreach (var month in new[] { "09", "10", "11" })
            x.Transfer(loan, cash, 60_000, $"2026-{month}-12", toCategoryId: repayments, fromCleared: "cleared", toCleared: "cleared");
        x.Transfer(loan, cash, 60_000, "2026-11-16", fromCleared: "cleared", toCleared: "cleared");
        x.Month("2026-09-01", (rent, 150_000), (food, 20_000), (payment, 5_000), (rainy, 1_000), (gym, 2_000), (repayments, 60_000));
        x.Month("2026-10-01", (rent, 150_000), (food, 20_000), (gym, 1_500), (repayments, 60_000));
        x.Month("2026-11-01", (food, 20_000), (payment, 3_000), (repayments, 60_000));
        return x;
    }

    internal static readonly (string Id, string Name, string Group, bool Hidden)[] RealShapeCategories =
    [
        ("cat-rent", "Rent", "grp-home", false), ("cat-gym", "Old Gym", "grp-home", true),
        ("cat-car-repayments", "Car Repayments", "grp-home", false), ("cat-phone", "Old Phone", "grp-home", true),
        ("cat-food", "Food", "grp-daily", false), ("cat-treats", "Treats", "grp-daily", false), ("cat-takeaway", "Old Takeaway", "grp-daily", true),
        ("cat-holiday", "Holiday", "grp-saving", true), ("cat-rainy", "Rainy Day", "grp-saving", false),
    ];

    /// <summary>The cash legs of the loan repayments, in date order: three categorised, the last with none.</summary>
    internal static List<string> RepaymentCashLegs(ExportBuilder x) =>
        x.Transactions.Where(t => t.AccountId == "acct-everyday" && t.TransferAccountId == "acct-car").OrderBy(t => t.Date).Select(t => t.Id!).ToList();

    [Fact]
    public void Real_shaped_data_with_every_group_flagged_brings_every_ordinary_category_across_in_its_own_group_as_the_source_has_it()
    {
        var x = RealShape();
        var plan = Plan(x);

        Assert.Equal(["Home", "Daily", "Saving"], plan.Groups.OrderBy(g => g.SortOrder).Select(g => g.Name));
        Assert.Equal(["grp-home", "grp-daily", "grp-saving"], plan.Groups.OrderBy(g => g.SortOrder).Select(g => g.SourceId));
        Assert.Equal(RealShapeCategories.Select(c => c.Id).Order(StringComparer.Ordinal), plan.Categories.Select(c => c.SourceId).Order(StringComparer.Ordinal));
        foreach (var (id, name, group, hidden) in RealShapeCategories)
        {
            var c = plan.Categories.Single(p => p.SourceId == id);
            Assert.Equal((name, group, hidden), (c.Name, c.Group.SourceId, c.Hidden));
        }
        foreach (var group in plan.Categories.GroupBy(c => c.Group.SourceId))
            Assert.Equal(RealShapeCategories.Where(c => c.Group == group.Key).Select(c => c.Id), group.OrderBy(c => c.SortOrder).Select(c => c.SourceId));

        var visa = CategoryRef.PaymentOf("acct-bluecard");
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202609, AmountCents: 5_000 } && a.Category == visa);
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202611, AmountCents: 3_000 } && a.Category == visa);
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202609, AmountCents: 1_000 } && a.Category.SourceId == "cat-rainy");
        Assert.True(Created(plan, "tx-pay").IsIncome);
        Assert.Equal("cat-food", Created(plan, "tx-card-food").Category!.SourceId);

        // The hidden category keeps its rows and allocations.
        Assert.Equal("cat-gym", Created(plan, "tx-gym").Category!.SourceId);
        Assert.Equal("cat-gym", Created(plan, "tx-gym-2").Category!.SourceId);
        Assert.Equal([(202609, 2_000L), (202610, 1_500L)], plan.AllocationSets.Where(a => a.Category.SourceId == "cat-gym").Select(a => (a.Month, a.AmountCents)));

        // Loan repayments: a pair each, the category on the cash leg, as cleared as YNAB had them; the uncategorised one waits.
        var legs = RepaymentCashLegs(x);
        foreach (var leg in legs.Take(3))
        {
            var row = Created(plan, leg);
            Assert.NotNull(row.Transfer);
            Assert.Equal(("cat-car-repayments", TransactionStateOf.Cleared, false), (row.Category?.SourceId, row.State, row.NeedsApproval));
            Assert.Equal((TransactionStateOf.Cleared, false), (row.Transfer!.State, row.Transfer.NeedsApproval));
            Assert.Empty(Codes(plan, leg));
        }
        var waiting = Created(plan, legs[3]);
        var waitingLeg = waiting.ImportId == ImportPlanner.ImportIdPrefix + legs[3] ? (waiting.State, waiting.NeedsApproval) : (waiting.Transfer!.State, waiting.Transfer.NeedsApproval);
        Assert.Equal(((CategoryRef?)null, TransactionStateOf.Uncleared, true), (waiting.Category, waitingLeg.State, waitingLeg.NeedsApproval));
        Assert.Contains("approved-without-category", Codes(plan, legs[3]));
        Assert.DoesNotContain(plan.AllocationSets, a => a.Category == CategoryRef.PaymentOf("acct-car"));
        Assert.Equal(3, plan.AllocationSets.Count(a => a.Category.SourceId == "cat-car-repayments"));
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));
        Assert.Contains(plan.Balances, b => b.Account == "Car Loan");

        Assert.Equal(["account-payment-category-matched", "approved-without-category", "approved-without-category", "loan-without-terms"], plan.Items.Select(i => i.Code).Order(StringComparer.Ordinal));
        var item = plan.Items.Single(i => i.Code == "account-payment-category-matched");
        Assert.Equal("cat-bluecard", item.SourceId);
        Assert.Equal("The category Bluecard in YNAB was taken as the payment category for the card Bluecard.", item.Text);
        Assert.Equal("Car Loan was brought across as a loan with no terms. Enter its rate and repayment. Its repayments came across in the "
            + "categories YNAB had for them, and the loan's own payment category here starts empty." + " When you enter its terms, set the next repayment date to the next one due: repayments already made are not matched to earlier dates.", plan.Items.Single(i => i.Code == "loan-without-terms").Text);
        Assert.Empty(plan.Available);
        AssertEveryRowPassesTheShapeRules(plan);
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void An_inflow_category_with_an_unexpected_name_is_still_income()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var group = x.Group("Container", isInternal: true);
        x.Category(group, " uncategorised ", isInternal: true);
        var inflow = x.Category(group, "Money To Share Out", isInternal: true);
        var row = x.Tx(cash, 1_000, payee: "Employer", categoryId: inflow);

        var plan = Plan(x);

        Assert.True(Created(plan, row).IsIncome);
        Assert.Empty(plan.Categories);
        Assert.Empty(plan.Groups);
    }

    [Fact]
    public void A_second_flagged_category_beside_the_named_inflow_category_is_treated_as_uncategorised_and_listed()
    {
        var x = RealShape();
        var extra = x.Category("grp-home", "Mystery Bucket", isInternal: true, id: "cat-mystery");
        var row = x.Tx("acct-everyday", -700, "2026-10-20", payee: "Somewhere", categoryId: extra, id: "tx-mystery");

        var plan = Plan(x);

        Assert.True(Created(plan, "tx-pay").IsIncome);
        Assert.DoesNotContain(plan.Categories, c => c.SourceId == extra);
        var created = Created(plan, row);
        Assert.Equal(((CategoryRef?)null, false, TransactionStateOf.Uncleared, true), (created.Category, created.IsIncome, created.State, created.NeedsApproval));
        var item = Assert.Single(plan.Items, i => i.SourceId == extra);
        Assert.Equal(("category-treated-as-uncategorised",
            "YNAB marks Mystery Bucket, in the group Home, as one of its own categories. It was treated as uncategorised: its transactions "
            + "wait here to be given a category."), (item.Code, item.Text));
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void A_category_treated_as_uncategorised_says_how_much_of_its_allocations_was_not_brought_across()
    {
        var x = RealShape();
        var extra = x.Category("grp-home", "Mystery Bucket", isInternal: true, id: "cat-mystery");
        x.Month("2026-12-01", (extra, 500));
        x.Month("2027-01-01", (extra, 300));

        var plan = Plan(x);

        Assert.DoesNotContain(plan.AllocationSets, a => a.Category.SourceId == extra);
        Assert.Equal(
            "YNAB marks Mystery Bucket, in the group Home, as one of its own categories. It was treated as uncategorised: its transactions "
            + "wait here to be given a category. Its allocations, $8.00 in all, were not brought across.",
            Assert.Single(plan.Items, i => i.SourceId == extra).Text);
    }

    [Fact]
    public void A_second_flagged_category_treated_as_uncategorised_is_listed_on_the_first_run_even_when_nothing_uses_it()
    {
        var x = RealShape();
        var extra = x.Category("grp-home", "Mystery Bucket", isInternal: true, id: "cat-mystery");

        var plan = Plan(x);

        Assert.DoesNotContain(plan.Categories, c => c.SourceId == extra);
        Assert.Equal(["category-treated-as-uncategorised"], Codes(plan, extra));
    }

    [Fact]
    public void Two_flagged_categories_neither_named_as_income_stop_the_plan_naming_both()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var group = x.Group("Container", isInternal: true);
        var first = x.Category(group, "Money One", isInternal: true);
        x.Category(group, "Money Two", isInternal: true, hidden: true);
        x.Tx(cash, 1_000, payee: "Employer", categoryId: first);
        Assert.Equal(
            "The import was stopped: YNAB marks more than one category as its own (Money One (in the group Container; YNAB marks the category as its own; "
            + "the category is not hidden); Money Two (in the group Container; YNAB marks the category as its own; the category is hidden)), "
            + "so the category it uses for income cannot be told apart. Nothing was imported.",
            Stopped(x));
    }

    [Fact]
    public void An_owners_category_named_like_the_income_category_and_not_flagged_is_an_ordinary_category()
    {
        var x = RealShape();
        var own = x.Category("grp-saving", "Ready to Assign");
        var row = x.Tx("acct-everyday", -800, "2026-10-06", payee: "Shop", categoryId: own);

        var plan = Plan(x);

        var created = Created(plan, row);
        Assert.Equal((own, false), (created.Category!.SourceId, created.IsIncome));
        Assert.Equal(("Ready to Assign", "grp-saving"), plan.Categories.Where(c => c.SourceId == own).Select(c => (c.Name, c.Group.SourceId)).Single());
        Assert.Empty(Codes(plan, own));
    }

    [Fact]
    public void A_card_that_no_category_matches_is_listed_when_it_is_created_and_a_loan_is_not()
    {
        var x = RealShape();
        x.Account("Greencard", "creditCard", id: "acct-greencard");

        var plan = Plan(x);

        Assert.Equal("No category in YNAB matched the card Greencard by name, so its payment category here starts with no allocations.",
            Assert.Single(plan.Items, i => i.Code == "account-payment-category-unmatched").Text);
        Assert.Equal("acct-greencard", plan.Items.Single(i => i.Code == "account-payment-category-unmatched").SourceId);
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void A_payment_category_is_matched_by_group_and_name_in_any_case_and_an_owners_category_of_a_cards_or_loans_name_elsewhere_stays_ordinary()
    {
        var x = RealShape();
        var loanPayment = x.Category("grp-payments", "  car loan ", id: "cat-car-payment");
        var ownCard = x.Category("grp-daily", "Bluecard", id: "cat-own-bluecard");
        var ownLoan = x.Category("grp-home", "Car Loan", id: "cat-own-car");
        var a = x.Tx("acct-everyday", -100, "2026-10-01", payee: "Shop", categoryId: ownCard);
        var b = x.Tx("acct-everyday", -100, "2026-10-01", payee: "Shop", categoryId: ownLoan);
        var c = x.Tx("acct-everyday", -100, "2026-10-01", payee: "Bank", categoryId: loanPayment);

        var plan = Plan(x);

        Assert.Equal(CategoryRef.PaymentOf("acct-car"), Created(plan, c).Category);
        Assert.Equal(ownCard, Created(plan, a).Category!.SourceId);
        Assert.Equal(ownLoan, Created(plan, b).Category!.SourceId);
        Assert.Equal(("Bluecard", "grp-daily"), plan.Categories.Where(k => k.SourceId == ownCard).Select(k => (k.Name, k.Group.SourceId)).Single());
        Assert.Equal(("Car Loan", "grp-home"), plan.Categories.Where(k => k.SourceId == ownLoan).Select(k => (k.Name, k.Group.SourceId)).Single());
        var item = Assert.Single(plan.Items, i => i.Code == "account-payment-category-matched");
        Assert.Equal("These categories in YNAB were taken as payment categories: Bluecard for the card Bluecard; car loan for the loan Car Loan.", item.Text);
        Assert.Equal("cat-bluecard,cat-car-payment", item.SourceId);
    }

    [Fact]
    public void A_category_in_the_payment_group_that_matches_no_account_is_ordinary_and_listed_once()
    {
        var x = RealShape();
        var gone = x.Category("grp-payments", "Gone Mastercard", id: "cat-gone");

        var plan = Plan(x);

        Assert.Equal(("Gone Mastercard", "grp-payments", false), plan.Categories.Where(c => c.SourceId == gone).Select(c => (c.Name, c.Group.SourceId, c.Hidden)).Single());
        Assert.Equal("Credit Card Payments", plan.Groups.Single(g => g.SourceId == "grp-payments").Name);
        var item = Assert.Single(plan.Items, i => i.SourceId == gone);
        Assert.Equal(("account-payment-category-without-account",
            "The category Gone Mastercard in the group Credit Card Payments matched no card or loan by name, so it was brought across as an ordinary category. "
            + "Its card may have been closed or deleted in YNAB."), (item.Code, item.Text));
    }

    [Fact]
    public void Two_cards_of_one_name_with_one_open_take_the_open_one_and_say_so()
    {
        var x = RealShape();
        x.Account("Bluecard", "creditCard", closed: true, id: "acct-bluecard-old");

        var plan = Plan(x);

        Assert.Equal(CategoryRef.PaymentOf("acct-bluecard"), plan.AllocationSets.First(a => a.Category.PaymentOfAccount is not null).Category);
        Assert.Equal("The category Bluecard in the group Credit Card Payments is named like 2 accounts. It was taken as the payment category for Bluecard, "
            + "the only one of them still open in YNAB.", Assert.Single(plan.Items, i => i.Code == "account-payment-category-open-one-taken").Text);
        Assert.Equal("acct-bluecard-old", Assert.Single(plan.Items, i => i.Code == "account-payment-category-unmatched").SourceId);
    }

    [Fact]
    public void Two_open_cards_of_one_name_stop_the_plan_naming_the_category_its_group_and_the_accounts()
    {
        var x = RealShape();
        x.Account("Bluecard", "creditCard", id: "acct-bluecard-two");
        Assert.Equal(
            "The import was stopped: the payment category Bluecard (in the group Credit Card Payments; YNAB does not mark the category as its own; "
            + "the category is not hidden) matches more than one account by name (2 accounts named Bluecard, 2 of them open), so it cannot be told apart.",
            Stopped(x));
    }

    [Fact]
    public void A_category_whose_group_is_missing_goes_to_the_hidden_group_if_hidden_and_to_the_removed_group_if_not()
    {
        var x = RealShape();
        var hidden = x.Category("grp-gone", "Old Hobby", hidden: true);
        var visible = x.Category("grp-gone", "Odd Jobs");

        var plan = Plan(x);

        Assert.Equal((ImportPlanner.HiddenGroupSourceId, true), plan.Categories.Where(c => c.SourceId == hidden).Select(c => (c.Group.SourceId, c.Hidden)).Single());
        Assert.Equal((ImportPlanner.RemovedGroupSourceId, true), plan.Categories.Where(c => c.SourceId == visible).Select(c => (c.Group.SourceId, c.Hidden)).Single());
        Assert.Equal("Hidden in YNAB", plan.Groups.Single(g => g.SourceId == ImportPlanner.HiddenGroupSourceId).Name);
        Assert.Equal("Removed in YNAB", plan.Groups.Single(g => g.SourceId == ImportPlanner.RemovedGroupSourceId).Name);
        Assert.Empty(Codes(plan, hidden));
        var item = Assert.Single(plan.Items, i => i.SourceId == visible);
        Assert.Equal(("category-group-gone",
            "The group of Odd Jobs is gone in YNAB, so it was brought across hidden in the group Removed in YNAB."), (item.Code, item.Text));
    }

    // ---------------------------------------------------------------- two categories of one name

    /// <summary>A visible Groceries and a hidden Groceries in another group.</summary>
    internal static ExportBuilder SameNameCase()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var (inflow, _) = x.Internals();
        var live = x.Category(x.Group("Everyday spending", isInternal: true), "Groceries", id: "cat-groceries");
        var hidden = x.Category(x.Group("Old things", isInternal: true, id: "grp-old"), "Groceries", hidden: true, id: "cat-old-groceries");
        x.Tx(cash, 300_000, "2026-09-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -4_200, "2026-09-03", payee: "Grocer", categoryId: hidden, id: "tx-old-shop");
        x.Split(cash, -9_000, "2026-09-07", "Big Shop", (hidden, -6_000, null), (live, -3_000, null));
        x.Tx(cash, -3_300, "2026-11-10", payee: "Grocer", categoryId: live, id: "tx-new-shop");
        x.Month("2026-09-01", (hidden, 15_000), (live, 5_000));
        return x;
    }

    [Fact]
    public void Two_categories_of_one_name_both_come_across_and_give_the_same_plan_hash_and_report_every_time()
    {
        var first = Plan(SameNameCase());
        var again = Plan(SameNameCase());
        Assert.Equal(("Groceries", true, "grp-old"), first.Categories.Where(c => c.SourceId == "cat-old-groceries").Select(c => (c.Name, c.Hidden, c.Group.SourceId)).Single());
        Assert.Equal(("Groceries", false), first.Categories.Where(c => c.SourceId == "cat-groceries").Select(c => (c.Name, c.Hidden)).Single());
        Assert.Equal("cat-old-groceries", Created(first, "tx-old-shop").Category!.SourceId);
        Assert.Equal("cat-groceries", Created(first, "tx-new-shop").Category!.SourceId);
        Assert.Empty(first.Items);
        Assert.Equal(first.PlanHash, again.PlanHash);
        Assert.Equal(first.Items, again.Items);
        Assert.Equal(first.Available, again.Available);
        Assert.Equal(first.Categories, again.Categories);
    }

    [Fact]
    public void Two_hidden_categories_of_one_name_in_one_group_both_come_across_without_a_rename()
    {
        var x = SameNameCase();
        var another = x.Category("grp-old", "Groceries", hidden: true, id: "cat-older-groceries");
        x.Tx("acct-everyday", -700, "2026-08-03", payee: "Grocer", categoryId: another, id: "tx-older-shop");

        var plan = Plan(x);

        var inOld = plan.Categories.Where(c => c.Group.SourceId == "grp-old").ToList();
        Assert.Equal(["cat-old-groceries", "cat-older-groceries"], inOld.Select(c => c.SourceId).Order(StringComparer.Ordinal));
        Assert.All(inOld, c => Assert.Equal(("Groceries", true), (c.Name, c.Hidden)));
        Assert.NotEqual(inOld[0].SortOrder, inOld[1].SortOrder);
        Assert.Equal("cat-older-groceries", Created(plan, "tx-older-shop").Category!.SourceId);
        Assert.Empty(plan.Items);
    }

    // ---------------------------------------------------------------- stops

    [Fact]
    public void Transactions_with_no_category_recognised_as_income_stop_the_plan()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var group = x.Group("Internal Master Category", isInternal: true);
        x.Category(group, "Uncategorized", isInternal: true);
        x.Tx(cash, -1_000, payee: "Shop", categoryId: x.Category(x.Group("Spending", isInternal: true), "Food"));
        Assert.Equal(
            "The import was stopped: the category YNAB uses for income could not be found, so income cannot be told from spending. Nothing was imported.",
            Stopped(x));
    }

    [Fact]
    public void An_income_named_category_that_is_not_flagged_itself_is_not_the_income_category_even_in_a_flagged_group()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var inflow = x.Category(x.Group("Internal Master Category", isInternal: true), "Inflow: Ready to Assign");
        x.Tx(cash, 1_000, payee: "Employer", categoryId: inflow);
        Assert.Contains("the category YNAB uses for income could not be found", Stopped(x));
    }

    [Fact]
    public void An_export_with_no_uncategorised_category_does_not_stop()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var inflow = x.Category(x.Group("Internal Master Category", isInternal: true), "Inflow: Ready to Assign", isInternal: true);
        x.Tx(cash, 1_000, payee: "Employer", categoryId: inflow);
        Assert.True(Assert.Single(Plan(x).Creates).Row.IsIncome);
    }

    // ---------------------------------------------------------------- negative allocations

    [Fact]
    public void A_negative_allocation_comes_across_as_it_is_and_the_budget_still_computes()
    {
        var x = RealShape();
        x.Month("2026-12-01", ("cat-food", -3_000));

        var plan = Plan(x);

        Assert.Contains(plan.AllocationSets, a => a.Month == 202612 && a.AmountCents == -3_000);
        Assert.DoesNotContain(plan.Items, i => i.Code.StartsWith("allocation-", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- payment categories and their accounts

    /// <summary>Two categories in the payment group named like one card (in different case): both are that card's payment category.</summary>
    internal static ExportBuilder TwoPaymentCategories(long first = 1_000, long second = 500, long? balanceA = null, long? balanceB = null, long? third = null)
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        x.Account("Visa", "creditCard", id: "acct-visa");
        var (inflow, _) = x.Internals();
        var group = x.Group("Credit Card Payments", isInternal: true);
        var payment = x.Category(group, "Visa", balanceCents: balanceA, id: "cat-visa-a");
        var leftover = x.Category(group, "VISA", hidden: true, balanceCents: balanceB, id: "cat-visa-b");
        if (third is long t) x.Month("2026-09-01", (payment, ImportPlanner.MaxCents), (leftover, 1), (x.Category(group, "visa", id: "cat-visa-c"), t));
        x.Tx(cash, 50_000, "2026-10-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -300, "2026-10-02", payee: "Bank", categoryId: payment, id: "tx-paid-a");
        x.Tx(cash, -200, "2026-10-03", payee: "Bank", categoryId: leftover, id: "tx-paid-b");
        x.Month("2026-10-01", (payment, first), (leftover, second));
        x.Month("2026-11-01", (payment, 400), (leftover, 100));
        return x;
    }

    [Fact]
    public void Two_source_categories_that_are_one_category_here_have_their_allocations_added_together_and_are_listed_once()
    {
        var plan = Plan(TwoPaymentCategories());

        var visa = CategoryRef.PaymentOf("acct-visa");
        Assert.Equal([(202610, 1_500L), (202611, 500L)],
            plan.AllocationSets.Where(a => a.Category == visa).Select(a => (a.Month, a.AmountCents)));
        Assert.Equal(visa, Created(plan, "tx-paid-a").Category);
        Assert.Equal(visa, Created(plan, "tx-paid-b").Category);
        Assert.Empty(plan.Categories);
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));

        var item = Assert.Single(plan.Items, i => i.Code == "allocation-categories-combined");
        Assert.Equal("cat-visa-a,cat-visa-b", item.SourceId);
        Assert.Equal(
            "The allocations of Visa in the group Credit Card Payments and VISA in the group Credit Card Payments were added together, "
            + "month by month: both are Visa here.", item.Text);
        Assert.Equal(["cat-visa-a,cat-visa-b"], plan.Items.Where(i => i.Code == "account-payment-category-matched").Select(i => i.SourceId));
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void The_plan_hash_of_combined_allocations_is_the_same_for_the_same_input_and_changes_with_either_amount()
    {
        var baseline = Plan(TwoPaymentCategories()).PlanHash;
        Assert.Equal(baseline, Plan(TwoPaymentCategories()).PlanHash);
        Assert.NotEqual(baseline, Plan(TwoPaymentCategories(first: 1_100)).PlanHash);
        Assert.NotEqual(baseline, Plan(TwoPaymentCategories(second: 600)).PlanHash);
    }

    [Fact]
    public void Combined_allocations_beyond_the_largest_amount_stop_the_plan()
    {
        var message = Stopped(TwoPaymentCategories(first: ImportPlanner.MaxCents, second: 1));
        Assert.Contains("largest amount", message);
        Assert.Contains("Visa", message);
    }

    [Fact]
    public void The_bound_is_held_to_the_final_sum_of_combined_allocations_not_to_a_running_sum()
    {
        var plan = Plan(TwoPaymentCategories(third: -1));
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202609, AmountCents: ImportPlanner.MaxCents } && a.Category == CategoryRef.PaymentOf("acct-visa"));
    }

    [Fact]
    public void Several_source_categories_that_are_one_category_here_give_one_available_line_compared_with_their_sum()
    {
        var probe = Plan(TwoPaymentCategories(balanceA: 1, balanceB: 0));
        var line = Assert.Single(probe.Available);
        Assert.Equal(("Visa", 1L), (line.Category, line.SourceCents));

        var exact = Plan(TwoPaymentCategories(balanceA: line.HereCents - 100, balanceB: 100));
        Assert.Empty(exact.Available);
    }

    [Fact]
    public void A_payment_category_whose_card_is_closed_in_the_source_matches_that_card()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var card = x.Account("Old Visa", "creditCard", closed: true);
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true), "Old Visa");
        var (inflow, _) = x.Internals();
        x.Tx(cash, 5_000, "2026-10-01", payee: "Employer", categoryId: inflow);
        var paid = x.Tx(cash, -500, "2026-10-02", payee: "Bank", categoryId: payment);
        x.Month("2026-10-01", (payment, 500));

        var plan = Plan(x);

        Assert.Equal(CategoryRef.PaymentOf(card), Created(plan, paid).Category);
        Assert.Contains(plan.AllocationSets, a => a.Category == CategoryRef.PaymentOf(card) && a.AmountCents == 500);
        Assert.Empty(plan.Categories);
    }

    [Fact]
    public void A_payment_category_whose_card_is_not_in_the_export_is_an_ordinary_category_used_or_not()
    {
        var x = RealShape();
        var used = x.Category("grp-payments", "Gone Mastercard", id: "cat-gone-used");
        var unused = x.Category("grp-payments", "Gone Amex", id: "cat-gone-unused");
        var paid = x.Tx("acct-everyday", -700, "2026-10-02", payee: "Bank", categoryId: used);

        var plan = Plan(x);

        Assert.Equal(("Gone Mastercard", false, "grp-payments"), plan.Categories.Where(c => c.SourceId == used).Select(c => (c.Name, c.Hidden, c.Group.SourceId)).Single());
        Assert.Equal(("Gone Amex", false, "grp-payments"), plan.Categories.Where(c => c.SourceId == unused).Select(c => (c.Name, c.Hidden, c.Group.SourceId)).Single());
        Assert.Equal("Credit Card Payments", plan.Groups.Single(g => g.SourceId == "grp-payments").Name);
        Assert.Equal(used, Created(plan, paid).Category!.SourceId);
        Assert.Equal(["account-payment-category-without-account"], Codes(plan, used));
        Assert.Equal(["account-payment-category-without-account"], Codes(plan, unused));
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));
    }

    // ---------------------------------------------------------------- the completeness stop and unknown account kinds

    private static ExportBuilder Incomplete(long? cleared, long? uncleared)
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        x.Tx(cash, 2_500, payee: "Employer", categoryId: inflow, approved: false);
        x.Tx(cash, 1_000, payee: "Employer", categoryId: inflow);
        x.Balance(cash, 4_000);
        if (cleared is not null || uncleared is not null) x.BalanceParts(cash, cleared, uncleared);
        return x;
    }

    [Theory]
    [InlineData(3_500L, 500L, "They add up to its cleared balance instead.")]
    [InlineData(500L, 3_500L, "They add up to its uncleared balance instead.")]
    [InlineData(null, null, "They match neither its cleared nor its uncleared balance.")]
    public void An_incomplete_export_stops_with_the_difference_the_rows_waiting_for_approval_and_which_part_of_the_balance_they_match(
        long? cleared, long? uncleared, string which)
    {
        Assert.Equal(
            "The import was stopped: the transactions of Everyday add up to $35.00 but its balance in YNAB is $40.00, $5.00 apart. "
            + $"1 of its transactions is not yet approved. {which} So the export looks incomplete. Nothing was imported.",
            Stopped(Incomplete(cleared, uncleared)));
    }

    [Fact]
    public void An_account_of_an_unknown_kind_off_the_budget_becomes_a_tracking_account_and_is_listed()
    {
        var x = RealShape();
        var odd = x.Account("Coin Jar", "cryptoWallet", onBudget: false);

        var plan = Plan(x);

        Assert.Equal((AccountGroup.Tracking, TrackingKind.Other), plan.Accounts.Where(a => a.SourceId == odd).Select(a => (a.Group, a.TrackingKind!.Value)).Single());
        Assert.Equal(("account-kind-unknown",
            "Coin Jar is a kind of account the app does not know and is kept off the budget in YNAB, so it was brought across as a tracking account."),
            plan.Items.Where(i => i.SourceId == odd).Select(i => (i.Code, i.Text)).Single());
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void An_account_of_an_unknown_kind_on_the_budget_stops_naming_it_and_its_kind_cut_to_a_safe_length()
    {
        var x = RealShape();
        x.Account("Coin Jar", "crypto<Wallet>\n" + new string('x', 60), onBudget: true);
        Assert.Equal(
            "The import was stopped: the account Coin Jar is of a kind the app does not know (cryptoWallet" + new string('x', 28) + "…).",
            Stopped(x));
    }
}
