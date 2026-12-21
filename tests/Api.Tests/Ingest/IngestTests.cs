using System.Net;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Ingest;

public class IngestTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static object Row(string importId, long amountCents = -1250, string payeeName = "Corner Deli", string date = "2026-11-14") =>
        new { importId, date, amountCents, payeeName, memo = "Card purchase" };

    // Security review, 21 December 2026: a NUL in an import id failed the batch on Postgres as a 500. Any control character is
    // refused before anything is read or written, in words that do not repeat the id.
    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(31)]
    [InlineData(127)]
    [InlineData(133)]
    public async Task An_import_id_holding_a_control_character_is_refused_and_nothing_is_imported(int control)
    {
        var account = await _api.CreateAccount($"Ingest Control Cash {control}");
        var importId = "ctl:" + (char)control + "x";

        var response = await _api.Post($"/api/ingest/accounts/{account}/transactions", new
        {
            source = "testbank",
            transactions = new object[] { Row($"ctl-ok:{control}"), Row(importId) },
        });

        Assert.Equal("Transaction 2's importId holds a control character, which import IDs may not. Nothing was imported.",
            await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Created_rows_are_uncleared_and_wait_for_approval()
    {
        var account = await _api.CreateAccount("Ingest Cash");

        var result = await _api.Ingest(account, Row("i1:a"), Row("i1:b", -300));

        Assert.Equal(2, result.GetProperty("created").GetInt32());
        Assert.Equal(0, result.GetProperty("duplicates").GetInt32());
        var first = result.GetProperty("results")[0];
        Assert.Equal("i1:a", first.Str("importId"));
        Assert.Equal("created", first.Str("status"));
        var row = await _api.Transaction(account, first.GetProperty("transactionId").GetGuid());
        Assert.Equal("uncleared", row.Str("state"));
        Assert.True(row.GetProperty("needsApproval").GetBoolean());
        Assert.Equal("Corner Deli", row.Str("payeeName"));
        Assert.Equal("Card purchase", row.Str("memo"));
    }

    [Fact]
    public async Task Posting_the_same_batch_twice_creates_nothing_the_second_time()
    {
        var account = await _api.CreateAccount("Idempotent Cash");
        var first = await _api.Ingest(account, Row("i2:a"), Row("i2:b"));

        var second = await _api.Ingest(account, Row("i2:a"), Row("i2:b"));

        Assert.Equal(0, second.GetProperty("created").GetInt32());
        Assert.Equal(2, second.GetProperty("duplicates").GetInt32());
        Assert.All(second.GetProperty("results").EnumerateArray(), r => Assert.Equal("duplicate", r.Str("status")));
        Assert.Equal(first.GetProperty("results")[0].GetProperty("transactionId").GetGuid(), second.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal(2, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Two_identical_purchases_on_one_day_stay_distinct_by_occurrence_index()
    {
        var account = await _api.CreateAccount("Twin Cash");
        var result = await _api.Ingest(account, Row("testbank:2026-11-14:-1250:abc:0"), Row("testbank:2026-11-14:-1250:abc:1"));
        Assert.Equal(2, result.GetProperty("created").GetInt32());
    }

    [Fact]
    public async Task Repeated_import_id_inside_one_batch_is_created_once()
    {
        var account = await _api.CreateAccount("Repeat Cash");
        var result = await _api.Ingest(account, Row("i3:a"), Row("i3:a"));
        Assert.Equal(1, result.GetProperty("created").GetInt32());
        Assert.Equal("duplicate", result.GetProperty("results")[1].Str("status"));
    }

    [Fact]
    public async Task Same_import_id_on_another_account_is_a_different_transaction()
    {
        var a = await _api.CreateAccount("Import Account A");
        var b = await _api.CreateAccount("Import Account B");
        await _api.Ingest(a, Row("shared:1"));
        var result = await _api.Ingest(b, Row("shared:1"));
        Assert.Equal(1, result.GetProperty("created").GetInt32());
    }

    [Fact]
    public async Task Deleting_an_imported_row_leaves_a_tombstone_and_it_is_never_imported_again()
    {
        var account = await _api.CreateAccount("Tombstone Cash");
        var first = await _api.Ingest(account, Row("i4:a"));
        var id = first.GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await _api.Delete($"/api/transactions/{id}")).StatusCode);
        await host.WithDbAsync(async db =>
            Assert.True(await db.Set<ImportTombstone>().AnyAsync(t => t.AccountId == account && t.ImportId == "i4:a")));

        var again = await _api.Ingest(account, Row("i4:a"));
        Assert.Equal(0, again.GetProperty("created").GetInt32());
        Assert.Equal(1, again.GetProperty("duplicates").GetInt32());
        var result = again.GetProperty("results")[0];
        Assert.Equal("previouslyDeleted", result.Str("status"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, result.GetProperty("transactionId").ValueKind);
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Batch_with_a_bad_row_creates_nothing()
    {
        var account = await _api.CreateAccount("Atomic Cash");
        var response = await _api.Post($"/api/ingest/accounts/{account}/transactions", new
        {
            source = "testbank",
            transactions = new object[] { Row("i5:a"), new { importId = "", date = "2026-11-14", amountCents = -100, payeeName = "Blank Id" } },
        });

        await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Imported_row_takes_the_payees_last_category()
    {
        var account = await _api.CreateAccount("Last Category Cash");
        var category = await _api.NewCategory("Coffee");
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -450, payeeName = "Bean Counter Cafe", categoryId = category });

        var result = await _api.Ingest(account, Row("i7:a", -500, "bean counter cafe"));

        var row = await _api.Transaction(account, result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal(category, row.GetProperty("categoryId").GetGuid());
        Assert.True(row.GetProperty("needsApproval").GetBoolean());
    }

    [Fact]
    public async Task Database_refuses_a_second_row_with_the_same_import_id_on_one_account()
    {
        var account = await _api.CreateAccount("Unique Index Cash");
        await _api.Ingest(account, Row("i8:a"));

        await host.WithDbAsync(async db =>
        {
            db.Add(new Transaction { AccountId = account, Date = new DateOnly(2026, 11, 14), AmountCents = -1, ImportId = "i8:a", CreatedAt = DateTimeOffset.UtcNow });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
    }

    [Fact]
    public async Task Ingest_into_a_missing_account_is_not_found()
    {
        var response = await _api.Post($"/api/ingest/accounts/{Guid.NewGuid()}/transactions", new { source = "testbank", transactions = new[] { Row("x") } });
        await TestApi.Problem(response, HttpStatusCode.NotFound);
    }
}
