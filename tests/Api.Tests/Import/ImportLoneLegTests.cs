using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Import;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The importer finds a transfer's other leg only through <see cref="TransferLegs.PartnerOf"/>, as every reader and writer does:
/// a row sharing a pair id with a row that does not mirror it is a lone leg with no other leg, never "the first row sharing the
/// pair id". The data is hand-made (no write path stores it). Every name and figure is invented.
/// </summary>
public class ImportLoneLegTests
{
    private static async Task<ImportSnapshot> SnapshotAsync(ImportApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(app.Budget);
        return await scope.ServiceProvider.GetRequiredService<ImportSnapshotLoader>().LoadAsync(default);
    }

    [Fact]
    public async Task A_lone_leg_the_source_no_longer_has_is_removed_alone_and_a_row_sharing_its_pair_id_is_not_its_other_leg()
    {
        using var app = new ImportApp { X = ExportBuilder.Household() };
        await app.ImportOk();
        Guid savings = Guid.Empty, bakery = Guid.Empty;
        await app.WithDbAsync(async db => savings = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-savings")).Id);
        // A row entered here on Savings, and the imported Bakery row on Everyday made a transfer leg to Savings that shares the
        // Savings row's pair id. The Savings row does not mirror it (no transfer, another amount), so Bakery is a lone leg.
        var here = (await app.Api.CreateTransaction(new { accountId = savings, date = "2026-11-12", amountCents = -700, categoryId = await app.Api.Spending() })).Id();
        var pair = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == here);
            row.TransferPairId = pair;
            var leg = await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:tx-bakery");
            leg.TransferAccountId = savings;
            leg.TransferPairId = pair;
            leg.ImportHash = ImportHashing.Compute(leg, []); // still untouched here
            bakery = leg.Id;
            await db.SaveChangesAsync();
        });
        app.X.Transactions.RemoveAll(t => t.Id == "tx-bakery");

        var plan = ImportPlanner.Plan(app.X.Build(), await SnapshotAsync(app), new ImportOptions(false));

        // Bakery has no other leg: it goes alone. Taking the Savings row for its other leg would have held the delete back
        // (the Savings row was entered here), or removed a row the source never had.
        var delete = Assert.Single(plan.Deletes);
        Assert.Equal(bakery, delete.RowId);
        Assert.DoesNotContain(delete.Held, h => h.Id == here);
        Assert.DoesNotContain(plan.Items, i => i.Code.StartsWith("gone-", StringComparison.Ordinal));
    }
}
