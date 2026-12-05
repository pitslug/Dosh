using System.Text.Json;

namespace Budgeting.Api.Tests.Budget;

/// <summary>The quick funding options of a leaf category: what each would set the month's allocation to (brief 5.4).</summary>
public class FundingOptionsTests
{
    /// <summary>Groceries needs 400.00 a month. Allocated 300, 400, 500 and spent 100, 200, 600 in September to November.</summary>
    private static async Task<Guid> ThreeMonthsOfGroceries(FixedDateApp app)
    {
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-09-01");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "monthly", 40000);
        foreach (var (month, allocated, spent) in new[] { ("2026-09", 30000, 10000), ("2026-10", 40000, 20000), ("2026-11", 50000, 60000) })
        {
            await app.Allocate(month, groceries, allocated);
            await app.Api.CreateTransaction(new { accountId = cash, date = month + "-15", amountCents = -spent, categoryId = groceries });
        }
        return groceries;
    }

    private static JsonElement Funding(JsonElement month, Guid category) => month.CategoryIn(category).GetProperty("funding");

    [Fact]
    public async Task Last_month_and_the_three_month_averages_come_from_the_months_before_the_one_viewed()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);

        var funding = Funding(await app.Month("2026-12"), groceries);

        Assert.Equal(50000, funding.Cents("lastMonthAllocatedCents"));
        Assert.Equal(60000, funding.Cents("lastMonthSpentCents"));
        Assert.Equal(40000, funding.Cents("averageAllocatedCents"));
        Assert.Equal(30000, funding.Cents("averageSpentCents"));
        Assert.Equal(3, funding.GetProperty("averageMonths").GetInt32());
    }

    [Fact]
    public async Task Funding_to_needed_adds_what_is_underfunded_and_trimming_takes_back_what_is_over()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);
        // 300.00 is left over from November, so December's top-up need is 100.00.
        await app.Allocate("2026-12", groceries, 4000);

        var short_ = Funding(await app.Month("2026-12"), groceries);
        Assert.Equal(10000, short_.Cents("toNeededCents"));
        Assert.Equal(0, short_.Cents("overfundedCents"));

        await app.Allocate("2026-12", groceries, 25000);
        var over = Funding(await app.Month("2026-12"), groceries);
        Assert.Equal(25000, over.Cents("toNeededCents"));
        Assert.Equal(15000, over.Cents("overfundedCents"));
    }

    [Fact]
    public async Task Trim_and_take_back_come_with_the_allocation_each_sets_so_the_client_works_nothing_out()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);
        // 300.00 left over from November; 550.00 allocated in December against a month's Needed of 100.00.
        await app.Allocate("2026-12", groceries, 55000);
        var wallet = await app.Api.CreateAccount("Spare cash", openingCents: 0, asAt: "2026-12-01");
        await app.Api.CreateTransaction(new { accountId = wallet, date = "2026-12-05", amountCents = -80000, categoryId = groceries });

        var month = await app.Month("2026-12");
        var funding = Funding(month, groceries);
        var figures = month.Figures(groceries);
        // Available 550.00 + 300.00 - 800.00 = 50.00: what is left is the smaller of that and the allocation.
        Assert.Equal(5000, figures.Cents("availableCents"));
        Assert.Equal(45000, funding.Cents("overfundedCents"));
        Assert.Equal(10000, funding.Cents("trimToCents"));        // trim back to the month's Needed: 550.00 - 450.00
        Assert.Equal(5000, funding.Cents("takeBackCents"));       // what is left
        Assert.Equal(50000, funding.Cents("takeBackToCents"));    // 550.00 - 50.00
    }

    [Fact]
    public async Task With_no_need_there_is_nothing_to_trim_and_with_money_carried_in_take_back_never_goes_below_zero()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var gifts = await app.Category("Gifts");
        await app.Allocate("2026-11", gifts, 30000);
        await app.Allocate("2026-12", gifts, 4000);
        var dining = await app.Category("Dining");
        await app.Allocate("2026-12", dining, 2000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -2500, categoryId = dining });

        var month = await app.Month("2026-12");

        var carried = Funding(month, gifts);
        Assert.Equal(JsonValueKind.Null, carried.GetProperty("trimToCents").ValueKind);
        Assert.Equal(4000, carried.Cents("takeBackCents"));   // Available is 340.00, but only the 40.00 allocated comes back
        Assert.Equal(0, carried.Cents("takeBackToCents"));
        var overspent = Funding(month, dining);
        Assert.Equal(0, overspent.Cents("takeBackCents"));    // overspent: nothing is left to take back
        Assert.Equal(2000, overspent.Cents("takeBackToCents"));
    }

    [Fact]
    public async Task The_averages_never_reach_back_before_the_budgets_first_month()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);

        var first = Funding(await app.Month("2026-09"), groceries);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("lastMonthAllocatedCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("averageSpentCents").ValueKind);
        Assert.Equal(0, first.GetProperty("averageMonths").GetInt32());

        var second = Funding(await app.Month("2026-10"), groceries);
        Assert.Equal(30000, second.Cents("averageAllocatedCents"));
        Assert.Equal(10000, second.Cents("averageSpentCents"));
        Assert.Equal(1, second.GetProperty("averageMonths").GetInt32());
    }

    [Fact]
    public async Task A_refund_month_counts_as_nothing_spent_and_a_category_with_no_need_is_never_overfunded()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var gifts = await app.Category("Gifts");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = 5000, categoryId = gifts });
        await app.Allocate("2026-12", gifts, 9000);

        var funding = Funding(await app.Month("2026-12"), gifts);

        Assert.Equal(0, funding.Cents("lastMonthSpentCents"));
        Assert.Equal(0, funding.Cents("overfundedCents"));
        Assert.Equal(9000, funding.Cents("toNeededCents"));
    }

    [Fact]
    public async Task A_loans_rows_in_an_earlier_month_add_no_empty_months_to_the_averages_because_they_have_no_budget_effect()
    {
        // Owner, 3 December 2026: only entries with a budget effect make a month have data. The loan's starting balance and
        // interest in October and November have none, so December is the budget's first month and there is nothing to average.
        using var app = new FixedDateApp("2026-12-10");
        var loan = await app.Api.CreateAccount("Car loan", group: "loan", openingCents: -1000000, asAt: "2026-10-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 20000, frequency = "monthly", nextDue = "2026-12-20" });
        await app.Api.CreateTransaction(new { accountId = loan, date = "2026-11-01", amountCents = -5000, payeeName = "Interest" });
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-12-01");
        var groceries = await app.Category("Groceries");

        var funding = Funding(await app.Month("2026-12"), groceries);

        Assert.Equal(0, funding.GetProperty("averageMonths").GetInt32());
        Assert.Equal(JsonValueKind.Null, funding.GetProperty("lastMonthAllocatedCents").ValueKind);
    }

    [Fact]
    public async Task A_cards_payment_category_has_no_spent_last_month_or_average_spent_because_what_left_it_was_paid_to_the_card()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Waratah card", group: "credit", asAt: "2026-11-01");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var groceries = await app.Category("Groceries");
        await app.Api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -20000, categoryId = groceries });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = -20000, transferAccountId = card });

        var month = await app.Month("2026-12");

        Assert.Equal(JsonValueKind.Null, Funding(month, payment).GetProperty("lastMonthSpentCents").ValueKind);
        // Nor an average of it (review of 3 December 2026).
        Assert.Equal(JsonValueKind.Null, Funding(month, payment).GetProperty("averageSpentCents").ValueKind);
        Assert.Equal(20000, Funding(month, groceries).Cents("lastMonthSpentCents"));
        Assert.Equal(20000, Funding(month, groceries).Cents("averageSpentCents"));
    }

    [Fact]
    public async Task The_averages_count_months_from_the_budgets_own_first_month_not_from_an_older_tracking_row()
    {
        using var app = new FixedDateApp("2026-12-10");
        // A tracking row (outside the budget) from June, months before the budget's own data.
        var super = await app.Api.CreateAccount("Super", group: "tracking", trackingKind: "super", openingCents: 0, asAt: "2026-06-01");
        // Only an import lands rows on a tracking account, so the row is stored directly.
        await app.WithDbAsync(async db =>
        {
            db.Add(new Budgeting.Api.Transactions.Transaction
            {
                AccountId = super, Date = new DateOnly(2026, 6, 15), AmountCents = 120000, ImportId = "ynab:super-june",
                State = Budgeting.Api.Transactions.TransactionState.Cleared, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        });
        var groceries = await ThreeMonthsOfGroceries(app);

        var october = Funding(await app.Month("2026-10"), groceries);

        Assert.Equal(1, october.GetProperty("averageMonths").GetInt32());
        Assert.Equal(30000, october.Cents("averageAllocatedCents"));
        Assert.Equal(10000, october.Cents("averageSpentCents"));
        Assert.Equal(JsonValueKind.Null, Funding(await app.Month("2026-09"), groceries).GetProperty("lastMonthAllocatedCents").ValueKind);
    }

    [Fact]
    public async Task A_category_that_holds_line_items_has_no_funding_options_of_its_own()
    {
        using var app = new FixedDateApp("2026-12-10");
        var group = await app.Api.CreateGroup("Bills");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        var power = await app.Api.CreateCategory(group, "Power", utilities);

        var month = await app.Month("2026-12");

        Assert.Equal(JsonValueKind.Null, month.CategoryIn(utilities).GetProperty("funding").ValueKind);
        Assert.Equal(JsonValueKind.Object, month.CategoryIn(power).GetProperty("funding").ValueKind);
    }
}
