using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Reports;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Getting started (owner, 19 December 2026; docs/SPEC.md 4.38): the month read says which of the five steps the budget has
/// done, as at today whatever month is viewed, and whether the suggested list is offered. The client works none of it out.
/// Today is 17 June 2026 throughout; every name and figure is invented.
/// </summary>
public class GettingStartedTests
{
    private const string Today = "2026-06-17";

    private static JsonElement Facts(JsonElement month) => month.GetProperty("gettingStarted");

    private static (bool Accounts, bool Pay, bool Envelopes, bool EveryDollar, bool Spending) Steps(JsonElement month)
    {
        var g = Facts(month);
        return (g.GetProperty("accounts").GetBoolean(), g.GetProperty("pay").GetBoolean(), g.GetProperty("envelopes").GetBoolean(),
            g.GetProperty("everyDollarHasAJob").GetBoolean(), g.GetProperty("spending").GetBoolean());
    }

    private static bool Offered(JsonElement month) => Facts(month).GetProperty("offersSuggestedList").GetBoolean();

    private static long StillNeeds(JsonElement month) => Facts(month).Cents("stillNeedsAJobCents");

    [Fact]
    public async Task A_new_budget_has_done_no_step_and_is_offered_the_suggested_list()
    {
        using var app = new FixedDateApp(Today);

        var month = await app.Month("2026-06");

        Assert.Equal((false, false, false, false, false), Steps(month));
        Assert.True(Offered(month));
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task Accounts_is_done_by_an_open_account_and_not_by_a_closed_one_and_a_starting_balance_is_no_spending()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-06-01");

        Assert.Equal((true, false, false, false, false), Steps(await app.Month("2026-06")));

        await app.WithDbAsync(async db =>
        {
            (await db.Set<Account>().FindAsync(cash))!.IsClosed = true;
            await db.SaveChangesAsync();
        });
        Assert.False(Steps(await app.Month("2026-06")).Accounts);
    }

    [Fact]
    public async Task Pay_is_done_by_an_active_pay_and_not_by_a_switched_off_pay_or_a_need_by_a_date()
    {
        using var app = new FixedDateApp(Today);
        var rent = await app.Api.NewCategory("Rent");
        await app.MonthlyBill("Rent", rent, 120_000, 1, "2026-06-01");
        Assert.False(Steps(await app.Month("2026-06")).Pay);

        var pay = await app.CreateScheduled(new
        {
            kind = "pay", name = "Wages", amountCents = 300_000, startDate = "2026-06-01",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-06-04", everyN = 2 },
        });
        Assert.True(Steps(await app.Month("2026-06")).Pay);

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{pay.Id()}", new { isActive = false }));
        Assert.False(Steps(await app.Month("2026-06")).Pay);
    }

    [Fact]
    public async Task Envelopes_is_done_by_a_shown_category_money_can_be_allocated_to()
    {
        using var app = new FixedDateApp(Today);
        // A card's payment category is no envelope, and the suggested list is still offered beside it.
        await app.Api.CreateAccount("Visa", group: "credit", openingCents: -10_000, asAt: "2026-06-01");
        var month = await app.Month("2026-06");
        Assert.False(Steps(month).Envelopes);
        Assert.True(Offered(month));

        // A hidden category is no envelope on the page, but the budget has a category, so the list is not offered.
        var old = await app.Api.NewCategory("Fax line");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{old}", new { isHidden = true }));
        month = await app.Month("2026-06");
        Assert.False(Steps(month).Envelopes);
        Assert.False(Offered(month));

        await app.Api.NewCategory("Groceries");
        Assert.True(Steps(await app.Month("2026-06")).Envelopes);
    }

    [Fact]
    public async Task A_parent_with_line_items_counts_through_its_shown_line_items()
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup("Car");
        var car = await app.Api.CreateCategory(group, "Running costs");
        var fuel = await app.Api.CreateCategory(group, "Fuel", car);
        Assert.True(Steps(await app.Month("2026-06")).Envelopes);

        // A hidden parent hides its line items with it.
        await app.Api.Ok(app.Api.Patch($"/api/categories/{car}", new { isHidden = true }));
        Assert.False(Steps(await app.Month("2026-06")).Envelopes);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{car}", new { isHidden = false }));
        Assert.True(Steps(await app.Month("2026-06")).Envelopes);

        await app.Api.Ok(app.Api.Patch($"/api/categories/{fuel}", new { isHidden = true }));
        Assert.False(Steps(await app.Month("2026-06")).Envelopes);
    }

    [Fact]
    public async Task Every_dollar_has_a_job_once_todays_month_has_an_allocation_and_nothing_left_unallocated_whatever_month_is_viewed()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-06-01");
        var groceries = await app.Api.NewCategory("Groceries");
        var rent = await app.Api.NewCategory("Rent");

        // Nothing unallocated but nothing allocated either: not done.
        Assert.False(Steps(await app.Month("2026-06")).EveryDollar);

        await app.StoreAsync(r => r.Add(cash, "2026-06-05", 100_000, t => t.IsIncome = true));
        var month = await app.Month("2026-06");
        Assert.False(Steps(month).EveryDollar);
        Assert.Equal(100_000, StillNeeds(month));

        await app.Allocate("2026-06", groceries, 40_000);
        month = await app.Month("2026-06");
        Assert.False(Steps(month).EveryDollar);
        Assert.Equal(60_000, StillNeeds(month));
        // Another month viewed reads today's month all the same.
        Assert.Equal(60_000, StillNeeds(await app.Month("2025-01")));

        // Money given a job in a later month is spoken for in today's too (its Unallocated counts what later months draw).
        await app.Allocate("2026-09", rent, 20_000);
        month = await app.Month("2026-09");
        Assert.False(Steps(month).EveryDollar);
        Assert.Equal(40_000, StillNeeds(month));

        await app.Allocate("2026-06", rent, 40_000);
        month = await app.Month("2026-09");
        Assert.True(Steps(month).EveryDollar);
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task Below_zero_unallocated_has_given_every_dollar_a_job_and_needs_nothing_more()
    {
        using var app = new FixedDateApp(Today);
        var groceries = await app.Api.NewCategory("Groceries");
        await app.Allocate("2026-06", groceries, 5_000);

        var month = await app.Month("2026-06");

        Assert.True(Steps(month).EveryDollar);
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task Spending_is_done_by_any_transaction_but_a_starting_balance_or_a_balancing_row()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 20_000, asAt: "2026-06-01");
        await app.StoreAsync(r => r.Add(cash, "2026-06-03", 500, t => { t.IsIncome = true; t.IsBalancing = true; }));
        Assert.False(Steps(await app.Month("2026-06")).Spending);

        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-06-10", -3_000, t => t.CategoryId = groceries));
        Assert.True(Steps(await app.Month("2026-06")).Spending);
    }

    [Fact]
    public async Task The_answer_to_an_allocation_carries_the_facts_too()
    {
        using var app = new FixedDateApp(Today);
        var groceries = await app.Api.NewCategory("Groceries");

        var written = await app.Api.Ok(app.Api.Put($"/api/budget/2026-06/categories/{groceries}", new { allocatedCents = 1_000 }));

        Assert.True(Steps(written).EveryDollar);
        Assert.False(Offered(written));
    }

    [Fact]
    public async Task The_facts_are_read_from_the_budget_reads_own_snapshot_with_no_query_of_their_own()
    {
        // Every fact comes from rows the read already loaded (docs/SPEC.md 4.38): a budget with every step done is read with
        // as many queries as one with none.
        async Task<(int Count, List<string> Commands)> ReadsAsync(bool everything)
        {
            var counter = new ReportReadCostTests.CommandCounter();
            using var app = new FixedDateApp(Today, counter);
            if (everything)
            {
                var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-06-01");
                var groceries = await app.Api.NewCategory("Groceries");
                await app.CreateScheduled(new
                {
                    kind = "pay", name = "Wages", amountCents = 300_000, startDate = "2026-06-01",
                    schedule = new { pattern = "everyNWeeks", anchor = "2026-06-04", everyN = 2 },
                });
                await app.StoreAsync(r => r.Add(cash, "2026-06-10", -3_000, t => t.CategoryId = groceries));
                await app.Allocate("2026-06", groceries, 10_000);
                Assert.Equal((true, true, true, true, true), Steps(await app.Month("2026-06")));
            }
            await app.Month("2026-06");
            counter.Commands.Clear();
            counter.Count = 0;
            counter.Counting = true;
            await app.Month("2026-06");
            counter.Counting = false;
            return (counter.Count, counter.Commands.ToList());
        }

        var none = await ReadsAsync(false);
        var all = await ReadsAsync(true);
        Assert.True(none.Count == all.Count, $"none done: {none.Count} reads; all done: {all.Count} reads.\n" + string.Join("\n---\n", all.Commands));
    }
}
