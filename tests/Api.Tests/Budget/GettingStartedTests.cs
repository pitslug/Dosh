using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Reports;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Getting started (owner, 19 December 2026; docs/SPEC.md 4.38): the month read says which of the six steps the budget has
/// done, as at today whatever month is viewed, and whether the suggested list is offered. The client works none of it out.
/// Every budget gets the facts, whatever its age and whoever reads it (owner, 19 December 2026: by what is done, never by
/// date). Today is 21 December 2026 throughout; every name and figure is invented.
/// </summary>
public class GettingStartedTests
{
    private const string Today = "2026-12-21";

    private static JsonElement Facts(JsonElement month) => month.GetProperty("gettingStarted");

    private static (bool Accounts, bool Pay, bool Envelopes, bool Needs, bool Allocated, bool Spending) Steps(JsonElement month)
    {
        var g = Facts(month);
        return (g.GetProperty("accounts").GetBoolean(), g.GetProperty("pay").GetBoolean(), g.GetProperty("envelopes").GetBoolean(),
            g.GetProperty("needs").GetBoolean(), g.GetProperty("allocated").GetBoolean(), g.GetProperty("spending").GetBoolean());
    }

    private static bool Offered(JsonElement month) => Facts(month).GetProperty("offersSuggestedList").GetBoolean();

    private static long StillNeeds(JsonElement month) => Facts(month).Cents("stillNeedsAJobCents");

    [Fact]
    public async Task A_new_budget_has_done_no_step_and_is_offered_the_suggested_list()
    {
        using var app = new FixedDateApp(Today);

        var month = await app.Month("2026-12");

        Assert.Equal((false, false, false, false, false, false), Steps(month));
        Assert.True(Offered(month));
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task Accounts_is_done_by_an_open_account_and_not_by_a_closed_one_and_a_starting_balance_is_no_spending()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");

        Assert.Equal((true, false, false, false, false, false), Steps(await app.Month("2026-12")));

        await app.WithDbAsync(async db =>
        {
            (await db.Set<Account>().FindAsync(cash))!.IsClosed = true;
            await db.SaveChangesAsync();
        });
        Assert.False(Steps(await app.Month("2026-12")).Accounts);
    }

    [Fact]
    public async Task Pay_is_done_by_an_active_pay_and_not_by_a_switched_off_pay_or_a_need_by_a_date()
    {
        using var app = new FixedDateApp(Today);
        var rent = await app.Api.NewCategory("Rent");
        await app.MonthlyBill("Rent", rent, 120_000, 1, "2026-12-01");
        Assert.False(Steps(await app.Month("2026-12")).Pay);

        var pay = await app.CreateScheduled(new
        {
            kind = "pay", name = "Wages", amountCents = 300_000, startDate = "2026-12-01",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 },
        });
        Assert.True(Steps(await app.Month("2026-12")).Pay);

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{pay.Id()}", new { isActive = false }));
        Assert.False(Steps(await app.Month("2026-12")).Pay);
    }

    [Fact]
    public async Task Envelopes_is_done_by_a_shown_category_money_can_be_allocated_to()
    {
        using var app = new FixedDateApp(Today);
        // A card's payment category is no envelope, and the suggested list is still offered beside it.
        await app.Api.CreateAccount("Visa", group: "credit", openingCents: -10_000, asAt: "2026-12-01");
        var month = await app.Month("2026-12");
        Assert.False(Steps(month).Envelopes);
        Assert.True(Offered(month));

        // A hidden category is no envelope on the page, but the budget has a category, so the list is not offered.
        var old = await app.Api.NewCategory("Fax line");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{old}", new { isHidden = true }));
        month = await app.Month("2026-12");
        Assert.False(Steps(month).Envelopes);
        Assert.False(Offered(month));

        await app.Api.NewCategory("Groceries");
        Assert.True(Steps(await app.Month("2026-12")).Envelopes);
    }

    [Fact]
    public async Task A_parent_with_line_items_counts_through_its_shown_line_items()
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup("Car");
        var car = await app.Api.CreateCategory(group, "Running costs");
        var fuel = await app.Api.CreateCategory(group, "Fuel", car);
        Assert.True(Steps(await app.Month("2026-12")).Envelopes);

        // A hidden parent hides its line items with it.
        await app.Api.Ok(app.Api.Patch($"/api/categories/{car}", new { isHidden = true }));
        Assert.False(Steps(await app.Month("2026-12")).Envelopes);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{car}", new { isHidden = false }));
        Assert.True(Steps(await app.Month("2026-12")).Envelopes);

        await app.Api.Ok(app.Api.Patch($"/api/categories/{fuel}", new { isHidden = true }));
        Assert.False(Steps(await app.Month("2026-12")).Envelopes);
    }

    [Fact]
    public async Task Needs_is_done_by_the_first_need_an_envelope_has()
    {
        using var app = new FixedDateApp(Today);
        var groceries = await app.Api.NewCategory("Groceries");
        var rent = await app.Api.NewCategory("Rent");
        Assert.False(Steps(await app.Month("2026-12")).Needs);

        await app.SetNeed(groceries, "monthly", 10_000);
        Assert.True(Steps(await app.Month("2026-12")).Needs);
        // Another month viewed says the same.
        Assert.True(Steps(await app.Month("2025-01")).Needs);

        await app.Api.Ok(app.Api.Put($"/api/categories/{groceries}/need", new { kind = "none" }));
        Assert.False(Steps(await app.Month("2026-12")).Needs);

        // A need by a date is one too.
        await app.MonthlyBill("Rent", rent, 120_000, 1, "2026-12-01");
        Assert.True(Steps(await app.Month("2026-12")).Needs);
    }

    [Fact]
    public async Task Needs_is_not_done_by_a_need_switched_off_or_on_a_hidden_category()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.NewCategory("Groceries");
        var rent = await app.Api.NewCategory("Rent");
        var bill = await app.MonthlyBill("Rent", rent, 120_000, 1, "2026-12-01");
        Assert.True(Steps(await app.Month("2026-12")).Needs);

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { isActive = false }));
        Assert.False(Steps(await app.Month("2026-12")).Needs);
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { isActive = true }));
        Assert.True(Steps(await app.Month("2026-12")).Needs);

        await app.Api.Ok(app.Api.Patch($"/api/categories/{rent}", new { isHidden = true }));
        Assert.False(Steps(await app.Month("2026-12")).Needs);
    }

    [Fact]
    public async Task Needs_is_not_done_by_the_need_a_loan_makes_for_its_repayment()
    {
        using var app = new FixedDateApp(Today);
        var loan = await app.Api.CreateAccount("Home loan", group: "loan", openingCents: -40_000_000, asAt: "2026-12-01",
            loan: new { rateBasisPoints = 625, repaymentCents = 310_000, frequency = "monthly", nextDue = "2027-01-01" });
        await app.Api.NewCategory("Groceries");
        var payment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();

        var month = await app.Month("2026-12");
        Assert.Equal("bill", month.CategoryIn(payment).GetProperty("need").Str("kind"));
        Assert.True(Steps(month).Envelopes);
        Assert.False(Steps(month).Needs);
    }

    [Fact]
    public async Task Needs_is_not_done_by_the_monthly_buffers_own_need()
    {
        using var app = new FixedDateApp(Today);
        var buffer = await app.Api.NewCategory("Buffer");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));

        var month = await app.Month("2026-12");
        Assert.True(month.GetProperty("buffer").GetProperty("inEffect").GetBoolean());
        Assert.False(Steps(month).Needs);
    }

    [Fact]
    public async Task Money_is_given_a_job_by_the_first_allocation_whatever_is_left_unallocated()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-12-01");
        var groceries = await app.Api.NewCategory("Groceries");
        // Nothing unallocated but nothing allocated either: not done.
        Assert.False(Steps(await app.Month("2026-12")).Allocated);

        await app.StoreAsync(r => r.Add(cash, "2026-12-05", 100_000, t => t.IsIncome = true));
        var month = await app.Month("2026-12");
        Assert.False(Steps(month).Allocated);
        Assert.Equal(100_000, StillNeeds(month));
        // Another month viewed reads today's month all the same.
        Assert.Equal(100_000, StillNeeds(await app.Month("2025-01")));

        await app.Allocate("2026-12", groceries, 100);
        month = await app.Month("2026-12");
        Assert.True(Steps(month).Allocated);
        Assert.Equal(99_900, StillNeeds(month));
        Assert.True(Steps(await app.Month("2025-01")).Allocated);

        // Taking it back again is as if it never was.
        await app.Allocate("2026-12", groceries, 0);
        Assert.False(Steps(await app.Month("2026-12")).Allocated);
    }

    [Theory]
    [InlineData("2026-11")]
    [InlineData("2027-03")]
    public async Task An_allocation_in_any_month_gives_money_a_job(string month)
    {
        using var app = new FixedDateApp(Today);
        await app.Allocate(month, await app.Api.NewCategory("Rent"), 1_000);

        Assert.True(Steps(await app.Month("2026-12")).Allocated);
    }

    [Fact]
    public async Task A_stored_allocation_of_zero_gives_nothing_a_job()
    {
        // Imports before December 2026 stored such rows; nothing writes one now.
        using var app = new FixedDateApp(Today);
        var rent = await app.Api.NewCategory("Rent");
        await app.Allocate("2026-12", rent, 1_000);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Budgeting.Api.Categories.Allocation>().SingleAsync(x => x.CategoryId == rent)).AmountCents = 0;
            await db.SaveChangesAsync();
        });

        Assert.False(Steps(await app.Month("2026-12")).Allocated);
    }

    [Fact]
    public async Task Below_zero_unallocated_needs_nothing_more()
    {
        using var app = new FixedDateApp(Today);
        await app.Allocate("2026-12", await app.Api.NewCategory("Groceries"), 5_000);

        Assert.Equal(0, StillNeeds(await app.Month("2026-12")));
    }

    [Fact]
    public async Task Spending_is_done_by_any_transaction_but_a_starting_balance_or_a_balancing_row()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 20_000, asAt: "2026-12-01");
        await app.StoreAsync(r => r.Add(cash, "2026-12-03", 500, t => { t.IsIncome = true; t.IsBalancing = true; }));
        Assert.False(Steps(await app.Month("2026-12")).Spending);

        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-12-10", -3_000, t => t.CategoryId = groceries));
        Assert.True(Steps(await app.Month("2026-12")).Spending);
    }

    [Fact]
    public async Task The_answer_to_an_allocation_carries_the_facts_too()
    {
        using var app = new FixedDateApp(Today);
        var groceries = await app.Api.NewCategory("Groceries");

        var written = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 1_000 }));

        Assert.True(Steps(written).Allocated);
        Assert.False(Offered(written));
    }

    [Fact]
    public async Task The_facts_are_read_from_the_budget_reads_own_rows_reading_each_table_once()
    {
        // Every fact comes from rows the read already loaded (docs/SPEC.md 4.38). A budget with every step done is read with as
        // many queries as one with none, and each table once.
        async Task<(int Count, List<string> Commands)> ReadsAsync(bool everything)
        {
            var counter = new ReportReadCostTests.CommandCounter();
            using var app = new FixedDateApp(Today, counter);
                if (everything)
            {
                var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-12-01");
                var groceries = await app.Api.NewCategory("Groceries");
                await app.CreateScheduled(new
                {
                    kind = "pay", name = "Wages", amountCents = 300_000, startDate = "2026-12-01",
                    schedule = new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 },
                });
                await app.StoreAsync(r => r.Add(cash, "2026-12-10", -3_000, t => t.CategoryId = groceries));
                await app.SetNeed(groceries, "monthly", 10_000);
                await app.Allocate("2026-12", groceries, 10_000);
                Assert.Equal((true, true, true, true, true, true), Steps(await app.Month("2026-12")));
            }
            await app.Month("2026-12");
            counter.Commands.Clear();
            counter.Count = 0;
            counter.Counting = true;
            await app.Month("2026-12");
            counter.Counting = false;
            return (counter.Count, counter.Commands.ToList());
        }

        var none = await ReadsAsync(false);
        var all = await ReadsAsync(true);
        var text = string.Join("\n---\n", all.Commands);
        Assert.True(none.Count == all.Count, $"none done: {none.Count} reads; all done: {all.Count} reads.\n" + text);
        foreach (var table in new[] { "Transactions", "Accounts", "Categories", "Allocations", "ScheduledItems", "Needs", "CategoryGroups" })
            Assert.True(all.Commands.Count(c => c.Contains($"FROM \"{table}\"", StringComparison.Ordinal)) == 1, $"{table} not read once:\n" + text);
        // The access filter's check and the budget row (weekday): nothing asks which other budgets the person can see.
        Assert.True(all.Commands.Count(c => c.Contains("FROM \"Budgets\"", StringComparison.Ordinal)) == 2, "Budgets:\n" + text);
    }

    [Fact]
    public async Task Every_budget_gets_the_facts_an_old_one_an_imported_one_and_a_second_one()
    {
        using var app = new FixedDateApp(Today);
        await app.WithDbAsync(async db =>
        {
            var budget = await db.Set<Budgeting.Api.Budgets.Budget>().SingleAsync(b => b.Id == TestHost.DefaultBudgetId);
            budget.CreatedAt = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
            budget.ImportSourceId = "plan-invented-1";
            await db.SaveChangesAsync();
        });
        var second = await Budgets.BudgetKit.CreateBudgetAsync(app.Api.Client, "Second budget");

        Assert.Equal(JsonValueKind.Object, Facts(await app.Month("2026-12")).ValueKind);
        Assert.Equal(JsonValueKind.Object, Facts(await app.Api.ForBudget(second).Get("/api/budget/2026-12")).ValueKind);
    }
}
