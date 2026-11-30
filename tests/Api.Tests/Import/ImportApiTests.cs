using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Tests.Import;

/// <summary>The three import endpoints with the stub source (SPEC 4.11): first import, preview, apply, the target and the lock.</summary>
public class ImportApiTests
{
    private static async Task<Guid> AccountId(ImportApp app, string externalId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Account>().SingleAsync(a => a.ExternalId == externalId)).Id);
        return id;
    }

    [Fact]
    public async Task A_first_import_brings_the_household_across_with_every_balance_equal()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();

        var report = await app.ImportOk();

        Assert.True(report.GetProperty("applied").GetBoolean());
        Assert.True(report.GetProperty("firstImport").GetBoolean());
        Assert.Equal(5, report.Count("accounts", "created"));
        foreach (var balance in report.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));

        foreach (var (external, cents) in new[] { ("acct-everyday", 500_000 + 300_000 - 4_200 - 1_500 - 3_300 - 9_000 - 50_000 - 1_000 - 60_000L),
                     ("acct-savings", 50_000L), ("acct-visa", -2_000 + 1_000L), ("acct-loan", -2_000_000 + 60_000L), ("acct-house", 60_000_000L) })
            Assert.Equal(cents, (await app.Api.Account(await AccountId(app, external))).Cents("balanceCents"));

        await app.WithDbAsync(async db =>
        {
            var budget = await db.Set<BudgetRow>().SingleAsync(b => b.Id == app.Budget);
            Assert.Equal(("ynab", ExportBuilder.DefaultPlanId), (budget.ImportSource, budget.ImportSourceId));
            var groceries = await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries");
            Assert.Equal(30_000, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == groceries.Id && a.Month == 202611)).AmountCents);
            var need = await db.Set<Need>().SingleAsync(n => n.CategoryId == groceries.Id);
            Assert.Equal((NeedKind.Monthly, 60_000L), (need.Kind, need.AmountCents));
            var removed = await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone");
            Assert.Equal(("Removed category 1", true), (removed.Name, removed.IsHidden));
            var everyday = await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-everyday");
            var reconciliation = await db.Set<Reconciliation>().SingleAsync(r => r.AccountId == everyday.Id);
            Assert.Equal(500_000 - 4_200, reconciliation.BalanceCents);
            Assert.All(await db.Set<Transaction>().Where(t => t.SplitParentId == null).ToListAsync(), t => Assert.NotNull(t.ImportHash));
            var loan = await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-loan");
            var repaymentId = "ynab:" + app.X.Transactions.Single(x => x.AccountId == "acct-everyday" && x.TransferAccountId == "acct-loan").Id;
            var repayment = await db.Set<Transaction>().SingleAsync(t => t.ImportId == repaymentId);
            Assert.Equal(loan.PaymentCategoryId, repayment.CategoryId);
        });
    }

    [Fact]
    public async Task Preview_writes_nothing_on_a_first_import_or_on_a_rerun_that_plans_updates_and_deletes()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var before = await app.DumpAsync();
        var first = await app.PreviewOk();
        Assert.True(first.Count("transactions", "created") > 5);
        Assert.Equal(before, await app.DumpAsync());

        await app.Api.Ok(app.Apply(first.Str("planHash")!));
        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "sourdough");
        app.X.Transactions.RemoveAll(t => t.Id == "tx-removed-category");
        var imported = await app.DumpAsync();
        var rerun = await app.PreviewOk();
        Assert.Equal((1, 1), (rerun.Count("transactions", "updated"), rerun.Count("transactions", "deleted")));
        Assert.Equal(imported, await app.DumpAsync());
    }

    [Fact]
    public async Task Apply_with_a_stale_hash_applies_nothing_and_answers_409_with_the_new_report()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var preview = await app.PreviewOk();
        app.X.Set("tx-bakery", nameof(YnabTransaction.Amount), -3_400_0L);
        app.X.Set("tx-pay", nameof(YnabTransaction.Amount), 300_100_0L);
        var before = await app.DumpAsync();

        var response = await app.Apply(preview.Str("planHash")!);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("plan-changed", body.Str("code"));
        var fresh = body.GetProperty("report");
        Assert.NotEqual(preview.Str("planHash"), fresh.Str("planHash"));
        Assert.Equal(before, await app.DumpAsync());
        await app.Api.Ok(app.Apply(fresh.Str("planHash")!));
    }

    [Fact]
    public async Task A_second_apply_after_a_successful_one_creates_nothing_valuations_and_reconciliations_included()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var after = await app.DumpAsync();

        var again = await app.PreviewOk();
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted" })
                Assert.Equal(0, again.Count(kind, what));
        Assert.Empty(again.Items());
        Assert.Equal(0, again.Count("transactions", "leftAlone"));
        await app.Api.Ok(app.Apply(again.Str("planHash")!));
        Assert.Equal(after, await app.DumpAsync());
    }

    [Fact]
    public async Task A_write_refused_late_rolls_everything_back_and_names_the_source_row()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var cash = await AccountId(app, "acct-everyday");
        app.X.Category(app.X.Groups.Single(g => g.Name == "Spending").Id!, "Brand New", id: "cat-brand-new");
        app.X.Tx("acct-everyday", -700, "2026-11-15", payee: "Newsagent", categoryId: "cat-brand-new", id: "tx-late");
        var preview = await app.PreviewOk();
        var before = await app.DumpAsync();

        // Between the plan and the write, the same row arrives through the bank feed.
        app.BeforeTransaction.Race = async () => await app.Api.Ingest(cash, new { importId = "ynab:tx-late", date = "2026-11-15", amountCents = -700 });
        var response = await app.Apply(preview.Str("planHash")!);

        Assert.True(app.BeforeTransaction.Ran);
        Assert.Contains("tx-late", await TestApi.Problem(response, HttpStatusCode.Conflict));
        await app.WithDbAsync(async db => Assert.False(await db.Set<Category>().AnyAsync(c => c.ExternalId == "cat-brand-new")));
        var rows = (await app.Api.Transactions(cash)).EnumerateArray().Where(t => t.Str("memo") == "" && t.Cents("amountCents") == -700).ToList();
        Assert.Single(rows);
    }

    [Fact]
    public async Task A_budget_that_is_not_empty_and_was_not_imported_is_refused()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.Api.CreateAccount("Already Here");
        Assert.Equal(ImportTarget.NotEmpty, await TestApi.Problem(await app.Preview(), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_different_plan_into_an_imported_budget_is_refused()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var other = ExportBuilder.Household();
        other.PlanId = "5d1c2b3a-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
        app.X = other;
        Assert.Equal(ImportTarget.OtherPlan, await TestApi.Problem(await app.Preview(), HttpStatusCode.Conflict));
    }

    [Theory]
    [InlineData("last-used")]
    [InlineData("default")]
    [InlineData("0B5E7C1A-3F2D-4E8B-9A61-2C4D6E8F0A1B ")]
    public async Task A_plan_id_that_is_an_alias_or_not_exactly_a_listed_id_is_refused(string planId)
    {
        using var app = new ImportApp();
        await TestApi.Problem(await app.Preview(planId: planId), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_plan_id_not_in_the_tokens_list_is_refused_and_never_fetched()
    {
        using var app = new ImportApp();
        app.Stub.HideOwnPlan = true;
        Assert.Equal(YnabImportService.PlanNotListed, await TestApi.Problem(await app.Preview(), HttpStatusCode.BadRequest));
        Assert.All(app.Stub.Requests, r => Assert.Equal("/v1/plans", r.Uri.AbsolutePath));
    }

    [Fact]
    public async Task A_plan_that_comes_back_with_another_id_is_refused()
    {
        using var app = new ImportApp();
        app.Stub.ServedPlanId = "5d1c2b3a-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
        Assert.Equal(YnabImportService.PlanMismatch, await TestApi.Problem(await app.Preview(), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task The_plan_list_echoes_a_month_only_when_it_is_a_valid_date()
    {
        using var app = new ImportApp();
        app.Stub.ExtraPlans.Add(new YnabPlanSummary { Id = "6e2d3c4b-5a6f-4b7c-8d9e-0f1a2b3c4d5e", Name = "Odd", FirstMonth = "<b>not a date</b>", LastMonth = "2026-11-01\n" });
        var plans = await app.Api.Ok(app.Post("plans", new { token = StubYnab.Token }));
        var odd = plans.EnumerateArray().Single(p => p.Str("name") == "Odd");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (odd.GetProperty("firstMonth").ValueKind, odd.GetProperty("lastMonth").ValueKind));
        var own = plans.EnumerateArray().Single(p => p.Str("id") == ExportBuilder.DefaultPlanId);
        Assert.Equal(("2026-01-01", "2026-11-01"), (own.Str("firstMonth"), own.Str("lastMonth")));
    }

    [Fact]
    public void The_request_body_never_prints_its_token()
    {
        var request = new ImportRequest(StubYnab.Token, ExportBuilder.DefaultPlanId, "hash", true);
        Assert.DoesNotContain(StubYnab.Token, request.ToString());
        Assert.DoesNotContain(StubYnab.Token, $"{request}");
    }

    [Fact]
    public async Task The_plan_list_offers_only_plans_whose_id_is_a_uuid()
    {
        using var app = new ImportApp();
        app.Stub.ExtraPlans.Add(new YnabPlanSummary { Id = "last-used", Name = "Alias" });
        var plans = await app.Api.Ok(app.Post("plans", new { token = StubYnab.Token }));
        var only = Assert.Single(plans.EnumerateArray());
        Assert.Equal(ExportBuilder.DefaultPlanId, only.Str("id"));
    }

    [Fact]
    public async Task A_member_is_refused_and_a_non_member_sees_no_such_budget()
    {
        using var app = new ImportApp();
        var member = await BudgetKit.AddUserAsync(app.Services, "import.member");
        var outsider = await BudgetKit.AddUserAsync(app.Services, "import.outsider");
        await BudgetKit.GrantAsync(app.Services, member, app.Budget);
        var body = new { token = StubYnab.Token, planId = ExportBuilder.DefaultPlanId };

        foreach (var action in new[] { "plans", "preview", "apply" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientAs(member).PostAsJsonAsync(app.Path(action), body)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await app.ClientAs(outsider).PostAsJsonAsync(app.Path(action), body)).StatusCode);
        }
        Assert.Empty(app.Stub.Requests);
    }

    [Fact]
    public async Task Another_budget_is_untouched_by_an_import()
    {
        using var app = new ImportApp();
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Untouched");
        var otherApi = app.Api.ForBudget(other);
        var account = await otherApi.CreateAccount("Other Everyday", openingCents: 12_345);
        await otherApi.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await otherApi.NewCategory("Other Food"), memo = "theirs" });
        var before = await OtherBudgetRows(app, other);

        app.X = ExportBuilder.Household();
        await app.ImportOk();

        Assert.Equal(before, await OtherBudgetRows(app, other));
        await app.WithDbAsync(async db => Assert.Null((await db.Set<BudgetRow>().SingleAsync(b => b.Id == other)).ImportSource));
    }

    private static async Task<string> OtherBudgetRows(ImportApp app, Guid budget)
    {
        var text = "";
        await app.WithDbAsync(async db =>
        {
            var rows = await db.Set<Transaction>().OrderBy(t => t.Id).Select(t => $"{t.Id}|{t.AmountCents}|{t.Memo}|{t.Revision}").ToListAsync();
            var accounts = await db.Set<Account>().OrderBy(a => a.Id).Select(a => $"{a.Id}|{a.Name}").ToListAsync();
            var categories = await db.Set<Category>().OrderBy(c => c.Id).Select(c => $"{c.Id}|{c.Name}").ToListAsync();
            text = string.Join("\n", rows.Concat(accounts).Concat(categories));
        }, budget);
        Assert.NotEmpty(text);
        return text;
    }

    [Fact]
    public async Task A_second_import_while_one_runs_is_refused_and_an_aborted_request_frees_the_lock()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        app.Stub.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var abort = new CancellationTokenSource();
        var running = app.Post("preview", new { token = StubYnab.Token, planId = app.X.PlanId }, ct: abort.Token);
        await app.Stub.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(ImportFeature.Busy, await TestApi.Problem(await app.Preview(), HttpStatusCode.Conflict));
        Assert.Equal(ImportFeature.Busy, await TestApi.Problem(await app.Apply("whatever"), HttpStatusCode.Conflict));

        abort.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        app.Stub.Gate = null;
        await WaitForAsync(async () => (await app.Preview()).StatusCode == HttpStatusCode.OK);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 50; i++)
        {
            if (await condition()) return;
            await Task.Delay(100);
        }
        Assert.Fail("The lock was not released.");
    }

    [Fact]
    public async Task An_imported_loan_with_no_terms_loads_everywhere_and_takes_its_terms_and_a_tracking_account_can_be_renamed_and_rekinded()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var report = await app.ImportOk();
        Assert.Contains(report.Items("loan-without-terms"), i => i.Str("sourceId") == "acct-loan");
        var loan = await AccountId(app, "acct-loan");

        Assert.Equal(JsonValueKind.Null, (await app.Api.Account(loan)).GetProperty("loan").ValueKind);
        Assert.True((await app.Api.Transactions(loan)).GetArrayLength() >= 2);
        await app.Api.Get("/api/budget/2026-11");
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new
        {
            loan = new { rateBasisPoints = 590, repaymentCents = 60_000, frequency = "monthly", nextDue = "2026-12-12" },
        }));
        Assert.Equal(590, (await app.Api.Account(loan)).GetProperty("loan").GetProperty("rateBasisPoints").GetInt32());

        var house = await AccountId(app, "acct-house");
        Assert.Equal(("other", 60_000_000L), ((await app.Api.Account(house)).Str("trackingKind"), (await app.Api.Account(house)).Cents("balanceCents")));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{house}", new { name = "Home", trackingKind = "property" }));
        var renamed = await app.Api.Account(house);
        Assert.Equal(("Home", "property"), (renamed.Str("name"), renamed.Str("trackingKind")));
    }
}
