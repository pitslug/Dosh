using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Reports;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Getting started (owner, 19 December 2026; docs/SPEC.md 4.38): the month read says which of the five steps the budget has
/// done, as at today whatever month is viewed, and whether the suggested list is offered. The client works none of it out.
/// Today is 21 December 2026 throughout, and each budget is made new (created on or after the cut-over, not imported) unless the test says otherwise; every name and figure is invented.
/// </summary>
public class GettingStartedTests
{
    private const string Today = "2026-12-21";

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
        await GettingStartedKit.MakeNewAsync(app);

        var month = await app.Month("2026-12");

        Assert.Equal((false, false, false, false, false), Steps(month));
        Assert.True(Offered(month));
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task Accounts_is_done_by_an_open_account_and_not_by_a_closed_one_and_a_starting_balance_is_no_spending()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");

        Assert.Equal((true, false, false, false, false), Steps(await app.Month("2026-12")));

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
        await GettingStartedKit.MakeNewAsync(app);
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
        await GettingStartedKit.MakeNewAsync(app);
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
        await GettingStartedKit.MakeNewAsync(app);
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
    public async Task Every_dollar_has_a_job_once_todays_month_has_nothing_left_unallocated_and_money_was_allocated_this_month_or_later()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-12-01");
        var groceries = await app.Api.NewCategory("Groceries");
        var rent = await app.Api.NewCategory("Rent");

        // Nothing unallocated but nothing allocated either: not done.
        Assert.False(Steps(await app.Month("2026-12")).EveryDollar);

        await app.StoreAsync(r => r.Add(cash, "2026-12-05", 100_000, t => t.IsIncome = true));
        var month = await app.Month("2026-12");
        Assert.False(Steps(month).EveryDollar);
        Assert.Equal(100_000, StillNeeds(month));

        await app.Allocate("2026-12", groceries, 40_000);
        month = await app.Month("2026-12");
        Assert.False(Steps(month).EveryDollar);
        Assert.Equal(60_000, StillNeeds(month));
        // Another month viewed reads today's month all the same.
        Assert.Equal(60_000, StillNeeds(await app.Month("2025-01")));

        // Money given a job in a later month is spoken for in today's too (its Unallocated counts what later months draw).
        await app.Allocate("2027-03", rent, 20_000);
        month = await app.Month("2027-03");
        Assert.False(Steps(month).EveryDollar);
        Assert.Equal(40_000, StillNeeds(month));

        await app.Allocate("2027-03", rent, 60_000);
        month = await app.Month("2027-03");
        Assert.True(Steps(month).EveryDollar);
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task An_allocation_only_in_a_later_month_gives_the_money_a_job_and_one_only_in_an_earlier_month_does_not()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app);
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var rent = await app.Api.NewCategory("Rent");
        var groceries = await app.Api.NewCategory("Groceries");
        // November's money, all given a job in November; none comes in December, so today's Unallocated is zero and only the
        // month of the allocation can answer.
        await app.StoreAsync(r => r.Add(cash, "2026-11-05", 10_000, t => t.IsIncome = true));
        await app.Allocate("2026-11", groceries, 10_000);
        var month = await app.Month("2026-12");
        Assert.Equal(0, StillNeeds(month));
        Assert.False(Steps(month).EveryDollar);

        await app.Allocate("2027-01", rent, 1_000);
        Assert.True(Steps(await app.Month("2026-12")).EveryDollar);
    }

    [Fact]
    public async Task Below_zero_unallocated_has_given_every_dollar_a_job_and_needs_nothing_more()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app);
        var groceries = await app.Api.NewCategory("Groceries");
        await app.Allocate("2026-12", groceries, 5_000);

        var month = await app.Month("2026-12");

        Assert.True(Steps(month).EveryDollar);
        Assert.Equal(0, StillNeeds(month));
    }

    [Fact]
    public async Task Spending_is_done_by_any_transaction_but_a_starting_balance_or_a_balancing_row()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app);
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
        await GettingStartedKit.MakeNewAsync(app);
        var groceries = await app.Api.NewCategory("Groceries");

        var written = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 1_000 }));

        Assert.True(Steps(written).EveryDollar);
        Assert.False(Offered(written));
    }

    [Fact]
    public async Task The_facts_are_read_from_the_budget_reads_own_rows_reading_each_table_once()
    {
        // Every fact comes from rows the read already loaded (docs/SPEC.md 4.38); whether the card shows reads the budget row the
        // read already reads (now with two more columns), and the budgets the person can see once. A budget with every step done is read with as many
        // queries as one with none, and each table once.
        async Task<(int Count, List<string> Commands)> ReadsAsync(bool everything)
        {
            var counter = new ReportReadCostTests.CommandCounter();
            using var app = new FixedDateApp(Today, counter);
            await GettingStartedKit.MakeNewAsync(app);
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
                await app.Allocate("2026-12", groceries, 10_000);
                Assert.Equal((true, true, true, true, true), Steps(await app.Month("2026-12")));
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
        foreach (var table in new[] { "Transactions", "Accounts", "Categories", "Allocations", "ScheduledItems", "CategoryGroups" })
            Assert.True(all.Commands.Count(c => c.Contains($"FROM \"{table}\"", StringComparison.Ordinal)) == 1, $"{table} not read once:\n" + text);
        // The access filter's check, the budget row (weekday, created, imported) and, on a new budget, the budgets the person can
        // see: three in all, never once per fact.
        Assert.True(all.Commands.Count(c => c.Contains("FROM \"Budgets\"", StringComparison.Ordinal)) == 3, "Budgets:\n" + text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_old_or_imported_budget_never_asks_which_budgets_the_person_can_see(bool imported)
    {
        // Only a new, not imported budget asks (docs/SPEC.md 4.38): the access filter's check and the budget row read Budgets, and
        // nothing more.
        var counter = new ReportReadCostTests.CommandCounter();
        using var app = new FixedDateApp(Today, counter);
        if (imported) await GettingStartedKit.MakeNewAsync(app, importSourceId: "plan-invented-2");
        else await GettingStartedKit.MakeNewAsync(app, GettingStartedKit.CutOver.AddDays(-1));
        await app.Month("2026-12");
        counter.Commands.Clear();
        counter.Count = 0;
        counter.Counting = true;
        var month = await app.Month("2026-12");
        counter.Counting = false;

        Assert.Equal(JsonValueKind.Null, Facts(month).ValueKind);
        Assert.True(counter.Commands.Count(c => c.Contains("FROM \"Budgets\"", StringComparison.Ordinal)) == 2, string.Join("\n---\n", counter.Commands));
    }

    [Fact]
    public async Task A_budget_created_before_the_cut_over_never_gets_the_card_whatever_its_steps()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app, GettingStartedKit.CutOver.AddSeconds(-1));
        await app.Api.NewCategory("Groceries");

        Assert.Equal(JsonValueKind.Null, Facts(await app.Month("2026-12")).ValueKind);
    }

    [Fact]
    public async Task A_budget_created_at_the_cut_over_gets_the_card()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app, GettingStartedKit.CutOver);

        Assert.Equal(JsonValueKind.Object, Facts(await app.Month("2026-12")).ValueKind);
    }

    [Fact]
    public async Task A_new_budget_an_import_brought_gets_no_card()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app, importSourceId: "plan-invented-1");

        Assert.Equal(JsonValueKind.Null, Facts(await app.Month("2026-12")).ValueKind);
    }

    [Fact]
    public async Task A_new_budget_gets_no_card_when_the_person_can_see_a_budget_created_before_it()
    {
        using var app = new FixedDateApp(Today);
        await GettingStartedKit.MakeNewAsync(app, GettingStartedKit.CutOver.AddDays(1));
        var second = await Budgets.BudgetKit.CreateBudgetAsync(app.Api.Client, "Second budget");
        await GettingStartedKit.SetCreatedAsync(app, second, GettingStartedKit.CutOver.AddDays(1).AddMinutes(1));

        // The first one, the earliest the person can see, keeps its card; the second one gets none.
        Assert.Equal(JsonValueKind.Object, Facts(await app.Month("2026-12")).ValueKind);
        Assert.Equal(JsonValueKind.Null, Facts(await app.Api.ForBudget(second).Get("/api/budget/2026-12")).ValueKind);
    }

    [Fact]
    public async Task A_member_who_sees_no_earlier_budget_gets_the_card_on_a_new_one_even_when_others_exist()
    {
        using var app = new FixedDateApp(Today);
        // An older budget the member is not given.
        await GettingStartedKit.MakeNewAsync(app, GettingStartedKit.CutOver.AddDays(-30));
        var fresh = await Budgets.BudgetKit.CreateBudgetAsync(app.Api.Client, "Their budget");
        await GettingStartedKit.SetCreatedAsync(app, fresh, GettingStartedKit.CutOver.AddDays(1));
        var member = await Budgets.BudgetKit.AddUserAsync(app.Services, "member-gs");
        await Budgets.BudgetKit.GrantAsync(app.Services, member, fresh);

        var month = await new TestApi(app.ClientAs(member), fresh).Get("/api/budget/2026-12");

        Assert.Equal(JsonValueKind.Object, Facts(month).ValueKind);
        // The admin sees the older budget, so the same budget shows them no card.
        Assert.Equal(JsonValueKind.Null, Facts(await app.Api.ForBudget(fresh).Get("/api/budget/2026-12")).ValueKind);
    }
}

/// <summary>Makes a test's budget new, old or imported for Getting started (docs/SPEC.md 4.38).</summary>
public static class GettingStartedKit
{
    public static readonly DateTimeOffset CutOver = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Sets the default budget's creation time (the cut-over by default) and import source id.</summary>
    public static Task MakeNewAsync(FixedDateApp app, DateTimeOffset? createdAt = null, string? importSourceId = null) =>
        app.WithDbAsync(async db =>
        {
            var budget = await db.Set<Budgeting.Api.Budgets.Budget>().SingleAsync(b => b.Id == TestHost.DefaultBudgetId);
            budget.CreatedAt = createdAt ?? CutOver;
            budget.ImportSourceId = importSourceId;
            await db.SaveChangesAsync();
        });

    public static Task SetCreatedAsync(FixedDateApp app, Guid budgetId, DateTimeOffset createdAt) =>
        app.WithDbAsync(async db =>
        {
            (await db.Set<Budgeting.Api.Budgets.Budget>().SingleAsync(b => b.Id == budgetId)).CreatedAt = createdAt;
            await db.SaveChangesAsync();
        });
}
