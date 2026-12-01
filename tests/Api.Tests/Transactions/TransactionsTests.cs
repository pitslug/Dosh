using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

public class TransactionsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task Created_transaction_has_the_contract_shape()
    {
        var account = await _api.CreateAccount("Shape Cash");
        var category = await _api.NewCategory("Eating out");

        var row = await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-12", amountCents = -4250, payeeName = "Saltwater Diner", categoryId = category, memo = "Lunch",
        });

        Assert.Equal(account, row.GetProperty("accountId").GetGuid());
        Assert.Equal("2026-11-12", row.Str("date"));
        Assert.Equal(-4250, row.Cents("amountCents"));
        Assert.Equal("Saltwater Diner", row.Str("payeeName"));
        Assert.Equal(category, row.GetProperty("categoryId").GetGuid());
        Assert.Equal("Eating out", row.Str("categoryName"));
        Assert.Equal("Lunch", row.Str("memo"));
        Assert.Equal("uncleared", row.Str("state"));
        Assert.False(row.GetProperty("needsApproval").GetBoolean());
        Assert.Empty(row.GetProperty("splits").EnumerateArray());
        Assert.Equal(-4250, row.Cents("runningBalanceCents"));
        foreach (var field in new[] { "payeeId", "isIncome", "isStartingBalance", "transferAccountId" })
            Assert.True(row.TryGetProperty(field, out _), field);
    }

    [Fact]
    public async Task List_is_uncleared_first_then_newest_first_with_running_balance_from_the_bottom()
    {
        var account = await _api.CreateAccount("Order Cash", openingCents: 100000, asAt: "2026-11-01");
        var settled = await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -10000, cleared = true, categoryId = await _api.Spending() });
        var newest = await _api.CreateTransaction(new { accountId = account, date = "2026-11-03", amountCents = -5000, categoryId = await _api.Spending() });
        var older = await _api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -2000, categoryId = await _api.Spending() });

        var rows = (await _api.Transactions(account)).EnumerateArray().ToList();

        // An older uncleared row still sits above every cleared row.
        Assert.Equal(new[] { newest.Id(), older.Id(), settled.Id() }, rows.Take(3).Select(r => r.Id()));
        Assert.True(rows[3].GetProperty("isStartingBalance").GetBoolean());
        Assert.Equal(new long[] { 83000, 88000, 90000, 100000 }, rows.Select(r => r.Cents("runningBalanceCents")));

        var account2 = await _api.Account(account);
        Assert.Equal(account2.Cents("clearedBalanceCents"), rows[2].Cents("runningBalanceCents"));
        Assert.Equal(account2.Cents("balanceCents"), rows[0].Cents("runningBalanceCents"));
        // Only real transactions: no expected rows, and no row carries a link to a need by a date or a pay (docs/SPEC.md 4.15).
        var list = await _api.Get($"/api/accounts/{account}/transactions");
        Assert.Equal(["transactions"], list.EnumerateObject().Select(p => p.Name));
        Assert.All(rows, r => Assert.DoesNotContain(r.EnumerateObject(), p => p.Name is "scheduledItemId" or "scheduledDate" or "expectedAmountCents"));
    }

    [Fact]
    public async Task A_body_carrying_a_scheduled_item_or_date_has_them_ignored_and_changes_nothing()
    {
        var account = await _api.CreateAccount("Ignored Link Cash", openingCents: 100000, asAt: "2026-11-01");
        var spending = await _api.Spending();
        var created = await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -2500, categoryId = spending, scheduledItemId = Guid.NewGuid(), scheduledDate = "2026-11-05",
        });
        var before = (await _api.Transactions(account)).GetRawText();
        var revision = 0;
        await host.WithDbAsync(async db => revision = (await db.Set<Transaction>().SingleAsync(t => t.Id == created.Id())).Revision);

        var patched = await _api.Ok(_api.Patch($"/api/transactions/{created.Id()}", new { scheduledItemId = Guid.NewGuid(), scheduledDate = "2026-11-20" }));

        Assert.False(patched.TryGetProperty("scheduledItemId", out _));
        Assert.Equal(before, (await _api.Transactions(account)).GetRawText());
        await host.WithDbAsync(async db => Assert.Equal(revision, (await db.Set<Transaction>().SingleAsync(t => t.Id == created.Id())).Revision));
    }

    [Fact]
    public async Task Filters_hide_rows_but_running_balance_stays_the_true_balance()
    {
        var account = await _api.CreateAccount("Filter Cash", openingCents: 50000, asAt: "2026-09-01");
        await _api.CreateTransaction(new { accountId = account, date = "2026-10-15", amountCents = -1000, cleared = true, categoryId = await _api.Spending() });
        var november = await _api.CreateTransaction(new { accountId = account, date = "2026-11-15", amountCents = -2000, cleared = true, categoryId = await _api.Spending() });

        var rows = (await _api.Transactions(account, "?from=2026-11-01&to=2026-11-30")).EnumerateArray().ToList();

        var only = Assert.Single(rows);
        Assert.Equal(november.Id(), only.Id());
        Assert.Equal(47000, only.Cents("runningBalanceCents"));
    }

    [Fact]
    public async Task Reconciled_rows_can_be_left_out_of_the_list()
    {
        var account = await _api.CreateAccount("Hide Reconciled Cash", openingCents: 1000);
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = 1000, addBalancingTransaction = false }));
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-20", amountCents = -300, categoryId = await _api.Spending() });

        Assert.Equal(2, (await _api.Transactions(account)).GetArrayLength());
        Assert.Equal(1, (await _api.Transactions(account, "?includeReconciled=false")).GetArrayLength());
    }

    [Fact]
    public async Task Bad_date_filter_is_a_bad_request()
    {
        var account = await _api.CreateAccount("Bad Filter Cash");
        await TestApi.Problem(await _api.GetResponse($"/api/accounts/{account}/transactions?from=15/11/2026"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Listing_a_missing_account_is_not_found()
    {
        await TestApi.Problem(await _api.GetResponse($"/api/accounts/{Guid.NewGuid()}/transactions"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Split_parent_and_lines_are_counted_once()
    {
        var account = await _api.CreateAccount("Split Cash", openingCents: 20000);
        var groceries = await _api.NewCategory("Split groceries");
        var household = await _api.NewCategory("Split household");

        var row = await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -9000, payeeName = "Harbour Grocer",
            splits = new[] { new { categoryId = groceries, amountCents = -7000, memo = "Food" }, new { categoryId = household, amountCents = -2000, memo = "Soap" } },
        });

        Assert.Equal(JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
        var splits = row.GetProperty("splits").EnumerateArray().ToList();
        Assert.Equal(new long[] { -7000, -2000 }, splits.Select(s => s.Cents("amountCents")));
        Assert.Equal("Split groceries", splits[0].Str("categoryName"));
        Assert.Equal(11000, row.Cents("runningBalanceCents"));
        Assert.Equal(11000, (await _api.Account(account)).Cents("balanceCents"));
        Assert.Equal(2, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Split_lines_must_add_up_to_the_transaction()
    {
        var account = await _api.CreateAccount("Bad Split Cash");
        var category = await _api.NewCategory("Bad split category");
        var response = await _api.Post("/api/transactions", new
        {
            accountId = account, date = "2026-11-05", amountCents = -9000,
            splits = new[] { new { categoryId = category, amountCents = -1000 } },
        });
        var detail = await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Contains("-$10.00", detail);
    }

    [Fact]
    public async Task Editing_a_split_replaces_its_lines()
    {
        var account = await _api.CreateAccount("Resplit Cash");
        var a = await _api.NewCategory("Resplit A");
        var b = await _api.NewCategory("Resplit B");
        var row = await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -3000,
            splits = new[] { new { categoryId = a, amountCents = -1000 }, new { categoryId = b, amountCents = -2000 } },
        });

        var edited = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new
        {
            amountCents = -4000,
            splits = new[] { new { categoryId = a, amountCents = -4000 } },
        }));

        Assert.Equal(-4000, Assert.Single(edited.GetProperty("splits").EnumerateArray()).Cents("amountCents"));
        await host.WithDbAsync(async db => Assert.Single(await db.Set<Transaction>().Where(t => t.SplitParentId == row.Id()).ToListAsync()));
    }

    [Fact]
    public async Task Category_must_be_a_leaf()
    {
        var account = await _api.CreateAccount("Leaf Cash");
        var groupId = await _api.CreateGroup("Leaf group");
        var parent = await _api.CreateCategory(groupId, "Parent");
        await _api.CreateCategory(groupId, "Child", parent);

        var response = await _api.Post("/api/transactions", new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = parent });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Income_goes_only_to_a_cash_account()
    {
        var card = await _api.CreateAccount("Income Card", group: "credit");
        var response = await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = 100, isIncome = true });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Posting_with_a_payee_name_finds_or_creates_the_payee_and_remembers_the_category()
    {
        var account = await _api.CreateAccount("Payee Cash");
        var first = await _api.NewCategory("Payee first");
        var second = await _api.NewCategory("Payee second");

        var a = await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, payeeName = "Quokka Books", categoryId = first });
        var b = await _api.CreateTransaction(new { accountId = account, date = "2026-11-06", amountCents = -200, payeeName = "  quokka   BOOKS ", categoryId = second });

        Assert.Equal(a.GetProperty("payeeId").GetGuid(), b.GetProperty("payeeId").GetGuid());
        var payee = (await _api.Get("/api/payees?query=quokka")).EnumerateArray().Single();
        Assert.Equal("Quokka Books", payee.Str("name"));
        Assert.Equal(second, payee.GetProperty("lastCategoryId").GetGuid());
    }

    [Fact]
    public async Task Deleting_a_typed_in_transaction_removes_it()
    {
        var account = await _api.CreateAccount("Delete Cash");
        var row = await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() });

        Assert.Equal(HttpStatusCode.OK, (await _api.Delete($"/api/transactions/{row.Id()}")).StatusCode);
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
        await TestApi.Problem(await _api.Delete($"/api/transactions/{row.Id()}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Transaction_cannot_be_added_to_a_closed_account()
    {
        var account = await _api.CreateAccount("Closed Cash");
        await _api.Ok(_api.Post($"/api/accounts/{account}/close", null));
        var response = await _api.Post("/api/transactions", new { accountId = account, date = "2026-11-05", amountCents = -100 });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Editing_an_older_rows_memo_does_not_rewrite_the_payees_last_category()
    {
        var account = await _api.CreateAccount("Last Category Edit Cash");
        var first = await _api.NewCategory("Last edit first");
        var second = await _api.NewCategory("Last edit second");
        var older = await _api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = "Echidna Electrics", categoryId = first });
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -100, payeeName = "Echidna Electrics", categoryId = second });

        await _api.Ok(_api.Patch($"/api/transactions/{older.Id()}", new { memo = "Light globes" }));

        var payee = (await _api.Get("/api/payees?query=echidna")).EnumerateArray().Single();
        Assert.Equal(second, payee.GetProperty("lastCategoryId").GetGuid());
    }

    [Fact]
    public async Task Split_line_cannot_be_patched_or_deleted_directly()
    {
        var account = await _api.CreateAccount("Split Line Cash");
        var a = await _api.NewCategory("Split line A");
        var b = await _api.NewCategory("Split line B");
        var row = await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -300,
            splits = new[] { new { categoryId = a, amountCents = -100 }, new { categoryId = b, amountCents = -200 } },
        });
        var line = row.GetProperty("splits")[0].Id();

        await TestApi.Problem(await _api.Patch($"/api/transactions/{line}", new { memo = "direct" }), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Delete($"/api/transactions/{line}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Reconciled_row_cannot_be_split_or_turned_into_a_transfer()
    {
        var account = await _api.CreateAccount("Reconciled Shape Cash");
        var other = await _api.CreateAccount("Reconciled Shape Other");
        var category = await _api.NewCategory("Reconciled shape category");
        var row = await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -500, cleared = true, categoryId = await _api.Spending() });
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -500, addBalancingTransaction = false }));

        await TestApi.Problem(
            await _api.Patch($"/api/transactions/{row.Id()}", new { splits = new[] { new { categoryId = category, amountCents = -500 } } }),
            HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Patch($"/api/transactions/{row.Id()}", new { transferAccountId = other }), HttpStatusCode.Conflict);
        Assert.Equal(0, (await _api.Transactions(other)).GetArrayLength());
    }
}
