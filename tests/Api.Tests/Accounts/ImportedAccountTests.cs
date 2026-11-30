using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// What an import needs of accounts (SPEC 3, 4.8 and 4.11): the shared account-creation core, a loan with no terms,
/// the tracking kind Other, and external ids unique within a budget.
/// </summary>
public class ImportedAccountTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());
    private static readonly DateOnly Today = new(2026, 11, 15);

    private async Task<Account> AddAsync(NewAccount spec)
    {
        Account? account = null;
        await InScopeAsync(host.Services, async (_, db) =>
        {
            account = await AccountCreation.AddAsync(db, new OccurrenceMatcher(db, TimeProvider.System), spec, Today);
            await db.SaveChangesAsync();
        });
        return account!;
    }

    [Fact]
    public async Task The_core_adds_a_loan_with_no_terms_its_payment_category_and_no_bill()
    {
        var loan = await AddAsync(new NewAccount("Core Loan", AccountGroup.Loan, null) { ExternalId = "core-loan" });

        await host.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<LoanTerms>().AnyAsync(t => t.AccountId == loan.Id));
            Assert.False(await db.Set<LoanRate>().AnyAsync(r => r.AccountId == loan.Id));
            var payment = await db.Set<Category>().SingleAsync(c => c.Id == loan.PaymentCategoryId);
            Assert.Equal((CategoryKind.LoanPayment, CategoryPriority.Critical, "Core Loan"), (payment.Kind, payment.Priority, payment.Name));
            Assert.False(await db.Set<ScheduledItem>().AnyAsync(s => s.CategoryId == payment.Id));
            Assert.Empty(await RowsAsync(db, loan.Id));
            Assert.Equal("core-loan", (await db.Set<Account>().SingleAsync(a => a.Id == loan.Id)).ExternalId);
        });
    }

    [Fact]
    public async Task The_core_adds_a_tracking_account_of_kind_other_with_its_valuation()
    {
        var shares = await AddAsync(new NewAccount("Core Shares", AccountGroup.Tracking, TrackingKind.Other) { AsAt = Today, OpeningCents = 1234500 });

        var view = await _api.Account(shares.Id);
        Assert.Equal("other", view.Str("trackingKind"));
        Assert.Equal(1234500, view.Cents("balanceCents"));
        await host.WithDbAsync(async db => Assert.Empty(await RowsAsync(db, shares.Id)));
    }

    [Fact]
    public async Task The_core_adds_no_starting_balance_without_an_opening_date()
    {
        var cash = await AddAsync(new NewAccount("Core Cash", AccountGroup.Cash, null) { OpeningCents = 5000 });
        Assert.Equal(0, (await _api.Account(cash.Id)).Cents("balanceCents"));
        await host.WithDbAsync(async db => Assert.Empty(await RowsAsync(db, cash.Id)));
    }

    [Fact]
    public async Task The_core_refuses_what_no_account_may_be()
    {
        async Task<ApiProblem> Refused(NewAccount spec)
        {
            ApiProblem? problem = null;
            await InScopeAsync(host.Services, async (_, db) => problem = await Assert.ThrowsAsync<ApiProblem>(() => AccountCreation.AddAsync(db, new OccurrenceMatcher(db, TimeProvider.System), spec, Today)));
            return problem!;
        }

        Assert.Equal(400, (await Refused(new NewAccount("No Kind", AccountGroup.Tracking, null) { AsAt = Today })).Status);
        Assert.Equal(400, (await Refused(new NewAccount("No Valuation", AccountGroup.Tracking, TrackingKind.Other))).Status);
        Assert.Equal(400, (await Refused(new NewAccount("Kind On Cash", AccountGroup.Cash, TrackingKind.Other))).Status);
        Assert.Equal(400, (await Refused(new NewAccount(" ", AccountGroup.Cash, null))).Status);
        Assert.Equal(400, (await Refused(new NewAccount("Terms On Cash", AccountGroup.Cash, null)
            { AsAt = Today, Loan = new LoanInput(500, 1000, LoanFrequency.Monthly, Today, null) })).Status);
    }

    [Fact]
    public async Task Several_cards_added_in_one_unit_of_work_get_their_own_order_and_payment_categories()
    {
        var accounts = new List<Account>();
        await InScopeAsync(host.Services, async (_, db) =>
        {
            accounts.Add(await AccountCreation.AddAsync(db, new OccurrenceMatcher(db, TimeProvider.System), new NewAccount("Batch Card One", AccountGroup.Credit, null), Today));
            accounts.Add(await AccountCreation.AddAsync(db, new OccurrenceMatcher(db, TimeProvider.System), new NewAccount("Batch Card Two", AccountGroup.Credit, null), Today));
            await db.SaveChangesAsync();
        });

        Assert.Equal(accounts[0].SortOrder + 1, accounts[1].SortOrder);
        await host.WithDbAsync(async db =>
        {
            var payments = await db.Set<Category>().Where(c => c.Id == accounts[0].PaymentCategoryId || c.Id == accounts[1].PaymentCategoryId).ToListAsync();
            Assert.Equal(2, payments.Select(p => p.SortOrder).Distinct().Count());
            Assert.Single(payments.Select(p => p.GroupId).Distinct());
        });
    }

    [Fact]
    public async Task The_close_rule_closes_an_imported_account_only_at_zero()
    {
        var spending = await _api.Spending();
        var settled = await AddAsync(new NewAccount("Closing At Zero", AccountGroup.Cash, null));
        var owing = await AddAsync(new NewAccount("Closing With Money", AccountGroup.Cash, null));
        await Ingest.ImportKit.AddAsync(host.Services, Plain(settled.Id, "src:z1", 5000, categoryId: spending));
        await Ingest.ImportKit.AddAsync(host.Services, Plain(settled.Id, "src:z2", -5000, categoryId: spending));
        await Ingest.ImportKit.AddAsync(host.Services, Plain(owing.Id, "src:z3", 700, categoryId: spending));

        await InScopeAsync(host.Services, async (_, db) =>
        {
            await AccountCreation.CloseAsync(db, await db.Set<Account>().SingleAsync(a => a.Id == settled.Id), Today);
            var refused = await Assert.ThrowsAsync<ApiProblem>(async () =>
                await AccountCreation.CloseAsync(db, await db.Set<Account>().SingleAsync(a => a.Id == owing.Id), Today));
            Assert.Equal(409, refused.Status);
            await db.SaveChangesAsync();
        });
        Assert.True((await _api.Account(settled.Id)).GetProperty("isClosed").GetBoolean());
        Assert.False((await _api.Account(owing.Id)).GetProperty("isClosed").GetBoolean());
    }

    [Fact]
    public async Task An_external_id_is_unique_within_a_budget_and_may_repeat_in_another()
    {
        await AddAsync(new NewAccount("External Original", AccountGroup.Cash, null) { ExternalId = "ext-1" });
        await InScopeAsync(host.Services, async (_, db) =>
            Assert.Equal(409, (await Assert.ThrowsAsync<ApiProblem>(() =>
                AccountCreation.AddAsync(db, new OccurrenceMatcher(db, TimeProvider.System), new NewAccount("External Copy", AccountGroup.Cash, null) { ExternalId = "ext-1" }, Today))).Status));

        // The database holds the rule too, for accounts, groups and categories alike.
        await host.WithDbAsync(async db =>
        {
            db.Add(new Account { Name = "External Raw", ExternalId = "ext-1" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
        var groupId = Guid.Empty;
        await host.WithDbAsync(async db =>
        {
            var group = new CategoryGroup { Name = "External Group", ExternalId = "ext-g" };
            db.Add(group);
            db.Add(new Category { GroupId = group.Id, Name = "External Category", ExternalId = "ext-c" });
            await db.SaveChangesAsync();
            groupId = group.Id;
        });
        await host.WithDbAsync(async db =>
        {
            db.Add(new CategoryGroup { Name = "External Group Copy", ExternalId = "ext-g" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
        await host.WithDbAsync(async db =>
        {
            db.Add(new Category { GroupId = groupId, Name = "External Category Copy", ExternalId = "ext-c" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
        // Rows with no external id never clash.
        await host.WithDbAsync(async db =>
        {
            db.Add(new Account { Name = "No External One" });
            db.Add(new Account { Name = "No External Two" });
            await db.SaveChangesAsync();
        });

        var other = await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("External Ids"));
        await host.WithDbAsync(async db =>
        {
            var group = new CategoryGroup { Name = "External Group", ExternalId = "ext-g" };
            db.Add(group);
            db.Add(new Category { GroupId = group.Id, Name = "External Category", ExternalId = "ext-c" });
            db.Add(new Account { Name = "External Original", ExternalId = "ext-1" });
            await db.SaveChangesAsync();
        }, other);
    }

    [Fact]
    public async Task A_tracking_account_of_kind_other_is_created_renamed_and_rekinded()
    {
        var id = await _api.CreateAccount("Coin Collection", group: "tracking", trackingKind: "other", openingCents: 80000);
        Assert.Equal("other", (await _api.Account(id)).Str("trackingKind"));

        await _api.Ok(_api.Patch($"/api/accounts/{id}", new { name = "Coins" }));
        await _api.Ok(_api.Patch($"/api/accounts/{id}", new { trackingKind = "investment" }));
        var view = await _api.Account(id);
        Assert.Equal(("Coins", "investment"), (view.Str("name"), view.Str("trackingKind")));

        await _api.Ok(_api.Patch($"/api/accounts/{id}", new { trackingKind = "other" }));
        Assert.Equal("other", (await _api.Account(id)).Str("trackingKind"));
    }

    [Fact]
    public async Task A_loan_still_needs_its_terms_when_added_by_hand()
    {
        var response = await _api.Post("/api/accounts", new { name = "Hand Loan", group = "loan", openingCents = 0, asAt = "2026-11-01" });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }
}

/// <summary>A loan with no terms (SPEC 4.8 as amended) works on every screen's endpoint, and gets its bill once terms are entered.</summary>
public class LoanWithoutTermsTests
{
    [Fact]
    public async Task A_loan_with_no_terms_loads_everywhere_and_then_takes_its_terms()
    {
        using var app = new FixedDateApp("2026-11-15");
        var cash = await app.Api.CreateAccount("Termless Cash", openingCents: 100000, asAt: "2026-11-01");
        Account? loan = null;
        await InScopeAsync(app.Services, async (_, db) =>
        {
            loan = await AccountCreation.AddAsync(db, new OccurrenceMatcher(db, TimeProvider.System), new NewAccount("Termless Loan", AccountGroup.Loan, null), new DateOnly(2026, 11, 15));
            await db.SaveChangesAsync();
        });
        var id = loan!.Id;
        var payment = loan.PaymentCategoryId!.Value;

        var listed = await app.Api.Account(id);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, listed.GetProperty("loan").ValueKind);
        Assert.Equal(payment, listed.GetProperty("paymentCategoryId").GetGuid());

        await app.Api.Ok(app.Api.Post($"/api/accounts/{id}/close", null));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{id}/reopen", null));

        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -30000, transferAccountId = id, categoryId = payment, cleared = true });
        Assert.Equal(1, (await app.Api.Transactions(id)).GetArrayLength());
        Assert.Equal(30000, (await app.Api.Account(id)).Cents("balanceCents"));
        var month = await app.Api.Get("/api/budget/2026-11");
        var repayment = month.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == payment);
        Assert.Equal(-30000, repayment.GetProperty("figures").Cents("activityCents"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, repayment.GetProperty("bill").ValueKind);
        var reconcile = await app.Api.Ok(app.Api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 0 }));
        Assert.True(reconcile.GetProperty("reconciled").GetBoolean());
        Assert.DoesNotContain((await app.Api.Get("/api/scheduled-items")).EnumerateArray(),
            i => i.GetProperty("categoryId").ValueKind != System.Text.Json.JsonValueKind.Null && i.GetProperty("categoryId").GetGuid() == payment);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{id}", new
        {
            loan = new { rateBasisPoints = 650, repaymentCents = 45000, frequency = "monthly", nextDue = "2026-12-01" },
        }));

        var withTerms = (await app.Api.Account(id)).GetProperty("loan");
        Assert.Equal((650, 45000L, "2026-12-01"), (withTerms.GetProperty("rateBasisPoints").GetInt32(), withTerms.Cents("repaymentCents"), withTerms.Str("nextDue")));
        var bill = Assert.Single((await app.Api.Get("/api/scheduled-items")).EnumerateArray(),
            i => i.GetProperty("categoryId").ValueKind != System.Text.Json.JsonValueKind.Null && i.GetProperty("categoryId").GetGuid() == payment);
        Assert.Equal(("bill", 45000L, "2026-12-01"), (bill.Str("kind"), bill.Cents("amountCents"), bill.Str("startDate")));
    }
}
