using System.Net;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Typed text is cleaned of control characters where its length is checked (<c>FieldLimits.Check</c>): Postgres refuses NUL in
/// text (22021) where sqlite keeps it, so one NUL in a memo would fail that write on Postgres forever (security review of
/// 21 December 2026). A control character becomes a space and the ends are trimmed. Names and figures are invented.
/// </summary>
public class ControlCharacterTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<Transaction> StoredAsync(Guid id)
    {
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().FirstAsync(t => t.Id == id));
        return row!;
    }

    private async Task<string> PayeeNameAsync(Guid payeeId)
    {
        var name = "";
        await host.WithDbAsync(async db => name = (await db.Set<Payee>().AsNoTracking().FirstAsync(p => p.Id == payeeId)).Name);
        return name;
    }

    [Fact]
    public async Task A_typed_memo_and_payee_lose_their_control_characters()
    {
        var cash = await _api.CreateAccount("Cc Cash", openingCents: 10_000);
        var id = (await _api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-10", amountCents = -500, categoryId = await _api.Spending(),
            memo = "milk\u0000and\tbread\u0007", payeeName = "\u0000Cc Corner\u0000Store",
        })).Id();

        var stored = await StoredAsync(id);
        Assert.Equal("milk and bread", stored.Memo);
        Assert.Equal("Cc Corner Store", await PayeeNameAsync(stored.PayeeId!.Value));

        await _api.Ok(_api.Patch($"/api/transactions/{id}", new { memo = "eggs\u0000" }));
        Assert.Equal("eggs", (await StoredAsync(id)).Memo);
    }

    [Fact]
    public async Task A_split_lines_memo_loses_its_control_characters()
    {
        var cash = await _api.CreateAccount("Cc Split Cash", openingCents: 10_000);
        var id = (await _api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-10", amountCents = -500,
            splits = new[] { new { categoryId = await _api.Spending(), amountCents = -500, memo = "one\u0000two" } },
        })).Id();

        string memo = "";
        await host.WithDbAsync(async db => memo = (await db.Set<Transaction>().AsNoTracking().FirstAsync(t => t.SplitParentId == id)).Memo);
        Assert.Equal("one two", memo);
    }

    [Fact]
    public async Task Account_category_and_group_names_lose_their_control_characters_and_one_of_only_control_characters_is_refused()
    {
        var account = await _api.CreateAccount("Cc\u0000Jar");
        Assert.Equal("Cc Jar", (await _api.Account(account)).Str("name"));
        var group = await _api.CreateGroup("Cc\u0000Group");
        var category = await _api.CreateCategory(group, "Cc\u0000Food");
        Assert.Equal("Cc Food", (await _api.Get("/api/categories")).EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .Single(c => c.Id() == category).Str("name"));

        Assert.Equal("A name is required.", await TestApi.Problem(await _api.Post("/api/accounts", new { name = "\u0000\u0007", group = "cash", openingCents = 0, asAt = "2026-11-01" }), HttpStatusCode.BadRequest));
        Assert.Equal("A name is required.", await TestApi.Problem(await _api.Patch($"/api/categories/{category}", new { name = "\u0000" }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task An_ingested_memo_and_payee_lose_their_control_characters()
    {
        var cash = await _api.CreateAccount("Cc Ingest Cash", openingCents: 10_000);
        var result = await _api.Ingest(cash, new { importId = "cc:1", date = "2026-11-10", amountCents = -300, payeeName = "Cc\u0000Bakery", memo = "rolls\u0000" });

        var stored = await StoredAsync(result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal("rolls", stored.Memo);
        Assert.Equal("Cc Bakery", await PayeeNameAsync(stored.PayeeId!.Value));
    }

    [Fact]
    public void A_name_holding_NUL_is_looked_up_only_by_its_cleaned_key_which_Postgres_can_take() =>
        // Postgres refuses NUL in text, even as a query's parameter: the key it had before cleaning was never stored there.
        Assert.Equal(["CC BAKERY"], Budgeting.Api.Payees.Payee.LookupKeys("Cc\u0000Bakery"));

    [Fact]
    public async Task A_payee_name_of_only_control_characters_names_no_payee()
    {
        var cash = await _api.CreateAccount("Cc Empty Payee Cash", openingCents: 10_000);
        var id = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1, categoryId = await _api.Spending(), payeeName = "\u0000" })).Id();
        Assert.Null((await StoredAsync(id)).PayeeId);
    }

    [Fact]
    public async Task An_ingested_name_with_a_tab_finds_the_payee_stored_under_its_cleaned_name()
    {
        // Security review, 21 December 2026: the key a name is found by is cleaned as the stored name is, so this is no twin
        // the unique index refuses for ever.
        var cash = await _api.CreateAccount("Cc Key Cash", openingCents: 10_000);
        var typed = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1, categoryId = await _api.Spending(), payeeName = "Cc Coles Supermarket" })).Id();

        var result = await _api.Ingest(cash, new { importId = "cc:key:1", date = "2026-11-11", amountCents = -2, payeeName = "Cc Coles\tSupermarket" });

        var ingested = await StoredAsync(result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal((await StoredAsync(typed)).PayeeId, ingested.PayeeId);
    }

    [Fact]
    public async Task A_payee_stored_before_cleaning_with_a_tab_in_its_name_is_still_found_by_the_same_text()
    {
        var cash = await _api.CreateAccount("Cc Legacy Cash", openingCents: 10_000);
        var legacy = new Payee { Name = "Cc Legacy\tShop" };
        await host.WithDbAsync(async db =>
        {
            db.Add(legacy);
            db.Add(new PayeeName { PayeeId = legacy.Id, Name = "Cc Legacy\tShop", NormalisedName = "CC LEGACY\tSHOP" });
            await db.SaveChangesAsync();
        });

        // Ingest (as an import re-run) sends the same text it sent before; a hand entry types the text afresh and is not covered.
        var result = await _api.Ingest(cash, new { importId = "cc:legacy:1", date = "2026-11-11", amountCents = -2, payeeName = "Cc Legacy\tShop" });

        Assert.Equal(legacy.Id, (await StoredAsync(result.GetProperty("results")[0].GetProperty("transactionId").GetGuid())).PayeeId);
        var named = 0;
        await host.WithDbAsync(async db => named = await db.Set<PayeeName>().CountAsync(n => n.NormalisedName.StartsWith("CC LEGACY")));
        Assert.Equal(1, named);
    }
}
