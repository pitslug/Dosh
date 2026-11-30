using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using static Budgeting.Api.Tests.Import.PlannerKit;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// System categories are recognised by name and only then by the source's own-use mark (SPEC 4.11, "Groups and
/// categories"); every other category is ordinary, whatever its marks. Pure, with invented exports.
/// </summary>
public class ImportInternalCategoryTests
{
    /// <summary>
    /// The owner's case: an ordinary, visible, used Groceries in an ordinary group that the source marks as one of its own.
    /// </summary>
    internal static ExportBuilder OwnersCase()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var (inflow, _) = x.Internals();
        var spending = x.Group("Everyday spending", id: "grp-spending");
        var groceries = x.Category(spending, "Groceries", isInternal: true, goalType: "MF", goalTargetCents: 20_000, id: "cat-groceries");
        var fun = x.Category(spending, "Fun", id: "cat-fun");
        x.Tx(cash, 300_000, "2026-09-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -4_200, "2026-09-03", payee: "Grocer", categoryId: groceries, id: "tx-shop");
        x.Split(cash, -9_000, "2026-09-07", "Big Shop", (groceries, -6_000, null), (fun, -3_000, null));
        x.Tx(cash, -3_300, "2026-11-10", payee: "Grocer", categoryId: groceries, id: "tx-new-shop");
        x.Month("2026-09-01", (groceries, 15_000), (fun, 5_000));
        x.Month("2026-11-01", (groceries, 10_000));
        return x;
    }

    /// <summary>A live Groceries in an ordinary group and a hidden Groceries in a group the source keeps for its own use.</summary>
    internal static ExportBuilder SameNameCase()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        var (inflow, _) = x.Internals();
        var live = x.Category(x.Group("Everyday spending"), "Groceries", id: "cat-groceries");
        var hidden = x.Category(x.Group("Hidden Categories", isInternal: true), "Groceries", hidden: true, goalType: "MF", goalTargetCents: 20_000, id: "cat-old-groceries");
        x.Tx(cash, 300_000, "2026-09-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -4_200, "2026-09-03", payee: "Grocer", categoryId: hidden, id: "tx-old-shop");
        x.Split(cash, -9_000, "2026-09-07", "Big Shop", (hidden, -6_000, null), (live, -3_000, null));
        x.Tx(cash, -3_300, "2026-11-10", payee: "Grocer", categoryId: live, id: "tx-new-shop");
        x.Month("2026-09-01", (hidden, 15_000), (live, 5_000));
        return x;
    }

    [Fact]
    public void A_visible_used_category_the_source_marks_as_its_own_in_an_ordinary_group_comes_across_as_it_is_and_is_listed_once()
    {
        var plan = Plan(OwnersCase());

        var groceries = plan.Categories.Single(c => c.SourceId == "cat-groceries");
        Assert.Equal(("Groceries", false, "grp-spending"), (groceries.Name, groceries.Hidden, groceries.Group.SourceId));
        Assert.Equal(new PlannedNeed(NeedKind.Monthly, 20_000, Budgeting.Engine.Needs.NeedMode.SetAside), groceries.Need);
        Assert.Equal("Everyday spending", plan.Groups.Single(g => g.SourceId == "grp-spending").Name);
        Assert.DoesNotContain(plan.Groups, g => g.SourceId is ImportPlanner.HiddenGroupSourceId or ImportPlanner.RemovedGroupSourceId);

        Assert.Equal("cat-groceries", Created(plan, "tx-shop").Category!.SourceId);
        Assert.Equal("cat-groceries", Created(plan, "tx-new-shop").Category!.SourceId);
        var split = plan.Creates.Single(c => c.Row.Splits is not null).Row;
        Assert.Equal(["cat-groceries", "cat-fun"], split.Splits!.Select(l => l.Category!.SourceId));
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202609, AmountCents: 15_000 } && a.Category.SourceId == "cat-groceries");
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202611, AmountCents: 10_000 } && a.Category.SourceId == "cat-groceries");
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));

        var item = Assert.Single(plan.Items, i => i.SourceId == "cat-groceries");
        Assert.Equal("category-marked-by-source", item.Code);
        Assert.Equal(
            "YNAB marks Groceries, in the group Everyday spending, as one of its own categories. It was brought across as an ordinary "
            + "category; check that its transactions and allocations look right.", item.Text);
        AssertEveryRowPassesTheShapeRules(plan);
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void A_visible_used_category_in_a_group_the_source_marks_as_its_own_comes_across_visible_in_a_group_of_that_name_and_is_listed_once()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var group = x.Group("Household", isInternal: true);
        var groceries = x.Category(group, "Groceries");
        x.Tx(cash, 5_000, payee: "Employer", categoryId: inflow);
        var used = x.Tx(cash, -1_200, payee: "Grocer", categoryId: groceries);

        var plan = Plan(x);

        var cat = plan.Categories.Single(c => c.SourceId == groceries);
        Assert.Equal(("Groceries", false, group), (cat.Name, cat.Hidden, cat.Group.SourceId));
        Assert.Equal("Household", plan.Groups.Single(g => g.SourceId == group).Name);
        Assert.Equal(groceries, Created(plan, used).Category!.SourceId);
        var item = Assert.Single(plan.Items, i => i.SourceId == groceries);
        Assert.Equal("category-group-marked-by-source", item.Code);
        Assert.Equal(
            "YNAB marks the group Household, which holds Groceries, as one of its own. Groceries is in use, so it was brought across "
            + "as an ordinary category in a group named Household; check that its transactions and allocations look right.", item.Text);
        ImportPlannerTests.AssertNoSourceTerms(plan);
    }

    [Fact]
    public void A_category_used_only_by_an_allocation_in_a_group_the_source_marks_as_its_own_comes_across_with_its_allocation()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var group = x.Group("Leftovers", isInternal: true);
        var bucket = x.Category(group, "Old Bucket", isInternal: true);
        x.Tx(cash, 5_000, "2026-10-01", payee: "Employer", categoryId: inflow);
        x.Month("2026-10-01", (bucket, 2_000));

        var plan = Plan(x);

        Assert.Equal((group, false), plan.Categories.Where(c => c.SourceId == bucket).Select(c => (c.Group.SourceId, c.Hidden)).Single());
        Assert.Contains(plan.AllocationSets, a => a.Category.SourceId == bucket && a.AmountCents == 2_000);
        Assert.Equal(["category-group-marked-by-source"], Codes(plan, bucket));
    }

    [Fact]
    public void A_hidden_category_in_a_group_the_source_marks_as_its_own_comes_across_hidden_in_the_hidden_group_unlisted()
    {
        var plan = Plan(SameNameCase());

        var hidden = plan.Categories.Single(c => c.SourceId == "cat-old-groceries");
        Assert.Equal(("Groceries", true, ImportPlanner.HiddenGroupSourceId), (hidden.Name, hidden.Hidden, hidden.Group.SourceId));
        Assert.Equal("Hidden in YNAB", plan.Groups.Single(g => g.SourceId == ImportPlanner.HiddenGroupSourceId).Name);
        Assert.DoesNotContain(plan.Groups, g => g.Name == "Hidden Categories");
        Assert.Equal(new PlannedNeed(NeedKind.Monthly, 20_000, Budgeting.Engine.Needs.NeedMode.SetAside), hidden.Need);
        Assert.Equal("cat-old-groceries", Created(plan, "tx-old-shop").Category!.SourceId);
        Assert.Contains(plan.AllocationSets, a => a is { Month: 202609, AmountCents: 15_000 } && a.Category.SourceId == "cat-old-groceries");
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void Two_categories_of_one_name_both_come_across_and_give_the_same_plan_hash_and_report_every_time()
    {
        var first = Plan(SameNameCase());
        var again = Plan(SameNameCase());
        Assert.Equal(2, first.Categories.Count(c => c.Name == "Groceries"));
        Assert.Equal("cat-groceries", Created(first, "tx-new-shop").Category!.SourceId);
        Assert.Equal(first.PlanHash, again.PlanHash);
        Assert.Equal(first.Items, again.Items);
        Assert.Equal(first.Available, again.Available);
        Assert.Equal(first.Categories, again.Categories);
    }

    [Fact]
    public void Two_hidden_categories_of_one_name_both_come_across_in_the_hidden_group_without_a_rename()
    {
        var x = SameNameCase();
        var another = x.Category(x.Groups.Single(g => g.Name == "Hidden Categories").Id!, "Groceries", hidden: true, id: "cat-older-groceries");
        x.Tx("acct-everyday", -700, "2026-08-03", payee: "Grocer", categoryId: another, id: "tx-older-shop");

        var plan = Plan(x);

        var inHidden = plan.Categories.Where(c => c.Group.SourceId == ImportPlanner.HiddenGroupSourceId).ToList();
        Assert.Equal(["cat-old-groceries", "cat-older-groceries"], inHidden.Select(c => c.SourceId).Order(StringComparer.Ordinal));
        Assert.All(inHidden, c => Assert.Equal(("Groceries", true), (c.Name, c.Hidden)));
        Assert.NotEqual(inHidden[0].SortOrder, inHidden[1].SortOrder);
        Assert.Equal("cat-older-groceries", Created(plan, "tx-older-shop").Category!.SourceId);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void A_visible_category_nothing_uses_in_a_group_the_source_marks_as_its_own_is_left_out_and_not_listed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var group = x.Group("Leftovers", isInternal: true);
        var unused = x.Category(group, "Mystery Bucket", isInternal: true);
        x.Tx(cash, 1_000, payee: "Employer", categoryId: inflow);
        x.Month("2026-11-01", (unused, 0));

        var plan = Plan(x);

        Assert.DoesNotContain(plan.Categories, c => c.SourceId == unused);
        Assert.Empty(plan.Groups);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void An_owners_category_named_like_the_income_category_in_an_ordinary_group_is_an_ordinary_category()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var own = x.Category(x.Group("Savings goals"), "Ready to Assign");
        x.Tx(cash, 5_000, payee: "Employer", categoryId: inflow);
        var row = x.Tx(cash, -800, payee: "Shop", categoryId: own);

        var plan = Plan(x);

        var created = Created(plan, row);
        Assert.Equal((own, false), (created.Category!.SourceId, created.IsIncome));
        Assert.Equal("Ready to Assign", plan.Categories.Single(c => c.SourceId == own).Name);
        Assert.Empty(Codes(plan, own));
    }

    [Fact]
    public void Transactions_with_no_category_recognised_as_income_stop_the_plan()
    {
        var x = new ExportBuilder(withInternals: false);
        var cash = x.Account("Everyday");
        var group = x.Group("Internal Master Category", isInternal: true);
        x.Category(group, "Uncategorized", isInternal: true);
        x.Tx(cash, 1_000, payee: "Employer", categoryId: x.Category(group, "Money In", isInternal: true));
        Assert.Equal(
            "The import was stopped: the category YNAB uses for income could not be found, so income cannot be told from spending. Nothing was imported.",
            Stopped(x));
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

    [Fact]
    public void A_payment_category_matching_two_cards_stops_the_plan_naming_its_group_its_marks_and_whether_it_is_hidden()
    {
        var x = new ExportBuilder();
        x.Account("Visa", "creditCard");
        x.Account("Visa", "creditCard");
        x.Category(x.Group("Card Payments", isInternal: true), "Visa", isInternal: true);
        Assert.Equal(
            "The import was stopped: the payment category Visa (in the group Card Payments; YNAB marks both the category and its group as its own; "
            + "the category is not hidden) matches more than one account by name, so it cannot be told apart.",
            Stopped(x));
    }

    // ---------------------------------------------------------------- negative allocations

    [Fact]
    public void A_negative_allocation_comes_across_as_it_is_and_the_budget_still_computes()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var (inflow, _) = x.Internals();
        var food = x.Category(x.Group("Spending"), "Groceries");
        x.Tx(cash, 10_000, "2026-10-01", payee: "Employer", categoryId: inflow);
        x.Month("2026-10-01", (food, 8_000));
        x.Month("2026-11-01", (food, -3_000));

        var plan = Plan(x);

        Assert.Contains(plan.AllocationSets, a => a.Month == 202611 && a.AmountCents == -3_000);
        Assert.DoesNotContain(plan.Items, i => i.Code.StartsWith("allocation-", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- two source categories, one category here

    /// <summary>A card's payment category beside a leftover hidden category of the card's name: both are that card's payment category.</summary>
    internal static ExportBuilder TwoPaymentCategories(long first = 1_000, long second = 500)
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday");
        x.Account("Visa", "creditCard", id: "acct-visa");
        var (inflow, _) = x.Internals();
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true), "Visa", isInternal: true, id: "cat-visa-a");
        var leftover = x.Category(x.Group("Hidden Categories", isInternal: true), "Visa", hidden: true, id: "cat-visa-b");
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
            "The allocations of Visa in the group Credit Card Payments and Visa in the group Hidden Categories were added together, "
            + "month by month: both are Visa here.", item.Text);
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

    // ---------------------------------------------------------------- payment categories and their accounts

    [Fact]
    public void A_payment_category_whose_card_is_closed_in_the_source_matches_that_card()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var card = x.Account("Old Visa", "creditCard", closed: true);
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true), "Old Visa", isInternal: true);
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
    public void A_payment_category_whose_card_is_not_in_the_export_is_left_out_when_nothing_uses_it()
    {
        var x = new ExportBuilder();
        x.Account("Everyday");
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true), "Gone Mastercard", isInternal: true);

        var plan = Plan(x);

        Assert.Empty(plan.Categories);
        Assert.Empty(Codes(plan, payment));
    }

    [Fact]
    public void A_payment_category_whose_card_is_not_in_the_export_comes_across_visible_in_its_groups_name_when_it_is_used()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var group = x.Group("Credit Card Payments", isInternal: true);
        var payment = x.Category(group, "Gone Mastercard", isInternal: true);
        var (inflow, _) = x.Internals();
        x.Tx(cash, 5_000, "2026-10-01", payee: "Employer", categoryId: inflow);
        var paid = x.Tx(cash, -700, "2026-10-02", payee: "Bank", categoryId: payment);

        var plan = Plan(x);

        var cat = plan.Categories.Single(c => c.SourceId == payment);
        Assert.Equal(("Gone Mastercard", false, group), (cat.Name, cat.Hidden, cat.Group.SourceId));
        Assert.Equal("Credit Card Payments", plan.Groups.Single(g => g.SourceId == group).Name);
        Assert.Equal(payment, Created(plan, paid).Category!.SourceId);
        Assert.Equal(["category-group-marked-by-source"], Codes(plan, payment));
        Assert.All(plan.Balances, b => Assert.Equal(b.SourceCents, b.HereCents));
    }

    [Fact]
    public void A_hidden_payment_category_whose_card_is_not_in_the_export_comes_across_in_the_hidden_group_unlisted()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true), "Gone Mastercard", isInternal: true, hidden: true);
        var (inflow, _) = x.Internals();
        x.Tx(cash, 5_000, "2026-10-01", payee: "Employer", categoryId: inflow);
        x.Tx(cash, -700, "2026-10-02", payee: "Bank", categoryId: payment);

        var plan = Plan(x);

        Assert.Equal(ImportPlanner.HiddenGroupSourceId, plan.Categories.Single(c => c.SourceId == payment).Group.SourceId);
        Assert.Empty(Codes(plan, payment));
    }
}
