using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A transfer arriving as one leg only (owner, 3 December 2026: it "shows up and asks for a category"): a stored cash leg
/// to a cash account or a card whose other leg is missing counts as uncategorised spending in the budget, and the register,
/// All accounts and the account's attention count ask for a category for it. The leg's absence is read from the stored
/// pair (<c>TransferPairId</c>), never from amounts. All names and figures are invented.
/// </summary>
public class LoneTransferLegTests
{
    private static JsonElement Row(JsonElement list, Guid id) =>
        list.GetProperty("transactions").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id);

    /// <summary>A transfer of 200.00 from Everyday to <paramref name="toGroup"/>, then its other leg removed from the database.</summary>
    private static async Task<(FixedDateApp App, Guid Cash, Guid Lone)> LoneLegAsync(string toGroup)
    {
        var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var other = await app.Api.CreateAccount("Other side", group: toGroup, openingCents: 0, asAt: "2026-12-01");
        var created = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = other });
        var lone = created.GetProperty("id").GetGuid();
        await app.WithDbAsync(async db =>
        {
            var leg = await db.Set<Transaction>().SingleAsync(t => t.AccountId == other && !t.IsStartingBalance);
            db.Remove(leg);
            await db.SaveChangesAsync();
        });
        return (app, cash, lone);
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("credit")]
    public async Task A_cash_leg_whose_other_leg_is_missing_asks_for_a_category_and_counts_as_uncategorised(string toGroup)
    {
        var (app, cash, lone) = await LoneLegAsync(toGroup);
        using var _ = app;

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.True(row.GetProperty("needsCategory").GetBoolean());
        Assert.True(row.GetProperty("needsAttention").GetBoolean());
        Assert.Equal(1, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());

        var all = await app.Api.Get("/api/transactions?category=none");
        Assert.Contains(all.GetProperty("transactions").EnumerateArray(), t => t.GetProperty("id").GetGuid() == lone);
        Assert.Equal(1, all.GetProperty("toCategoriseCount").GetInt32());

        Assert.Equal(-20_000, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }

    [Fact]
    public async Task A_transfer_with_both_legs_asks_for_nothing()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-12-01");
        var created = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = savings });

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), created.GetProperty("id").GetGuid());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(0, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }

    [Fact]
    public async Task Making_the_lone_leg_a_plain_row_with_a_category_answers_it()
    {
        var (app, cash, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var spending = await app.Api.Spending();

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { transferAccountId = (Guid?)null, categoryId = spending }));

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("transferAccountId").ValueKind);
        Assert.Equal(0, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(0, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }
}
