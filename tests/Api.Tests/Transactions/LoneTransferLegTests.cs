using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A transfer arriving as one leg only (owner, 3 December 2026): a stored cash leg to a cash account or a card whose other
/// leg is missing counts as uncategorised spending in the budget (SPEC 2.4), so its money shows in Uncategorised instead of
/// vanishing. The register does not flag the row yet (owner, 3 December 2026: the flag was backed out); that is pinned
/// here as it stands. All names and figures are invented.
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
    public async Task A_cash_leg_whose_other_leg_is_missing_shows_its_money_in_Uncategorised_and_is_not_flagged_yet(string toGroup)
    {
        var (app, cash, lone) = await LoneLegAsync(toGroup);
        using var _ = app;

        Assert.Equal(-20_000, (await app.Month("2026-12")).Cents("uncategorisedCents"));
        // Not flagged yet (backed out, owner, 3 December 2026): the row reads as a transfer with no budget effect.
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());
    }

    [Fact]
    public async Task A_transfer_with_both_legs_shows_nothing_in_Uncategorised()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-12-01");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = savings });

        Assert.Equal(0, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }
}
