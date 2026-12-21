using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A closed account's balance stays where the close left it (docs/SPEC.md 4.4, security review of 21 December 2026): a hand
/// write never deletes a row on it, or changes the amount, account or transfer of one, on either leg of a transfer. The
/// category, memo and payee stay open. Names and figures are invented.
/// </summary>
public class ClosedAccountBalanceTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    /// <summary>A closed account holding a spend and the income that paid for it, so it closed at zero.</summary>
    private async Task<(Guid Account, Guid Spend, Guid Income)> ClosedAsync(string name)
    {
        var account = await _api.CreateAccount(name);
        var spend = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-10", amountCents = -500, categoryId = await _api.Spending(), payeeName = name + " Shop" })).Id();
        var income = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-09", amountCents = 500, isIncome = true })).Id();
        await _api.Ok(_api.Post($"/api/accounts/{account}/close", null));
        return (account, spend, income);
    }

    private static async Task<(string Detail, string? Code)> RefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (body.GetProperty("detail").GetString()!, body.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private async Task<Transaction?> StoredAsync(Guid id)
    {
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id));
        return row;
    }

    [Fact]
    public async Task Deleting_a_row_on_a_closed_account_is_refused_and_the_row_stays()
    {
        var (_, spend, _) = await ClosedAsync("Cab Old Jar");

        Assert.Equal(("Cab Old Jar is closed. Reopen it first.", "account_closed"), await RefusedAsync(await _api.Delete($"/api/transactions/{spend}")));

        Assert.NotNull(await StoredAsync(spend));
    }

    [Fact]
    public async Task Changing_the_amount_or_the_account_of_a_row_on_a_closed_account_is_refused()
    {
        var (_, spend, _) = await ClosedAsync("Cab Old Tin");
        var open = await _api.CreateAccount("Cab Open Tin");

        Assert.Equal("account_closed", (await RefusedAsync(await _api.Patch($"/api/transactions/{spend}", new { amountCents = -600 }))).Code);
        Assert.Equal("account_closed", (await RefusedAsync(await _api.Patch($"/api/transactions/{spend}", new { accountId = open }))).Code);
        Assert.Equal("account_closed", (await RefusedAsync(await _api.Patch($"/api/transactions/{spend}", new { transferAccountId = open, categoryId = (Guid?)null }))).Code);

        var stored = (await StoredAsync(spend))!;
        Assert.Equal((-500L, (Guid?)null), (stored.AmountCents, stored.TransferAccountId));
    }

    [Fact]
    public async Task A_closed_accounts_row_still_takes_a_category_a_memo_and_a_payee()
    {
        var (_, spend, _) = await ClosedAsync("Cab Old Box");
        var other = await _api.NewCategory("Cab Other");

        await _api.Ok(_api.Patch($"/api/transactions/{spend}", new { categoryId = other, memo = "noted", payeeName = "Cab Renamed Shop" }));
        // Sending the amount it already has changes nothing, so it is not refused.
        await _api.Ok(_api.Patch($"/api/transactions/{spend}", new { amountCents = -500 }));

        var stored = (await StoredAsync(spend))!;
        Assert.Equal((other, "noted", -500L), (stored.CategoryId!.Value, stored.Memo, stored.AmountCents));
    }

    [Fact]
    public async Task A_transfer_with_a_closed_account_keeps_its_amount_its_accounts_and_both_legs_from_the_open_side()
    {
        var cash = await _api.CreateAccount("Cab Cash", openingCents: 10_000);
        var jar = await _api.CreateAccount("Cab Transfer Jar");
        var transfer = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -500, transferAccountId = jar })).Id();
        await _api.CreateTransaction(new { accountId = jar, date = "2026-11-11", amountCents = -500, categoryId = await _api.Spending() });
        await _api.Ok(_api.Post($"/api/accounts/{jar}/close", null));

        Assert.Equal(("Cab Transfer Jar is closed. Reopen it first.", "account_closed"), await RefusedAsync(await _api.Delete($"/api/transactions/{transfer}")));
        Assert.Equal("account_closed", (await RefusedAsync(await _api.Patch($"/api/transactions/{transfer}", new { amountCents = -700 }))).Code);
        Assert.Equal("account_closed", (await RefusedAsync(await _api.Patch($"/api/transactions/{transfer}", new { transferAccountId = (Guid?)null, categoryId = await _api.Spending() }))).Code);
        await _api.Ok(_api.Patch($"/api/transactions/{transfer}", new { memo = "kept" }));

        var stored = (await StoredAsync(transfer))!;
        Assert.Equal((-500L, (Guid?)jar, "kept"), (stored.AmountCents, stored.TransferAccountId, stored.Memo));
    }

    [Fact]
    public async Task A_bulk_delete_naming_a_row_on_a_closed_account_is_refused_whole_and_deletes_nothing()
    {
        var (_, spend, _) = await ClosedAsync("Cab Bulk Jar");
        var open = await _api.CreateAccount("Cab Bulk Open", openingCents: 1_000);
        var other = (await _api.CreateTransaction(new { accountId = open, date = "2026-11-10", amountCents = -100, categoryId = await _api.Spending() })).Id();

        var (detail, code) = await RefusedAsync(await _api.Post("/api/transactions/bulk", new { ids = new[] { other, spend }, action = "delete" }));

        Assert.Equal(("Cab Bulk Jar is closed. Reopen it first.", "account_closed"), (detail, code));
        Assert.NotNull(await StoredAsync(other));
        Assert.NotNull(await StoredAsync(spend));
    }

    [Fact]
    public async Task A_reconciled_split_whose_line_memo_holds_a_control_character_still_takes_a_category_only_change()
    {
        // A memo stored before text was cleaned keeps its tab; sending it back with a new category is no change to the memo.
        var cash = await _api.CreateAccount("Cab Split Cash", openingCents: 10_000);
        var food = await _api.Spending();
        var other = await _api.NewCategory("Cab Split Other");
        var id = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -500, splits = new[] { new { categoryId = food, amountCents = -500, memo = "bread" } } })).Id();
        await host.WithDbAsync(async db =>
        {
            var parent = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
            parent.State = TransactionState.Reconciled;
            var line = await db.Set<Transaction>().SingleAsync(t => t.SplitParentId == id);
            line.Memo = "bread\tand rolls";
            line.State = TransactionState.Reconciled;
            await db.SaveChangesAsync();
        });

        await _api.Ok(_api.Patch($"/api/transactions/{id}", new { splits = new[] { new { categoryId = other, amountCents = -500, memo = "bread\tand rolls" } } }));

        Transaction? stored = null;
        await host.WithDbAsync(async db => stored = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.SplitParentId == id));
        Assert.Equal((other, "bread\tand rolls", TransactionState.Reconciled), (stored!.CategoryId!.Value, stored.Memo, (await StoredAsync(id))!.State));
    }
}
