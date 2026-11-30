using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>Imported rows reach the matcher through the ingest path, under the amount band of SPEC 4.15 R2.</summary>
public class ImportAmountBandTests
{
    [Fact]
    public async Task An_imported_row_outside_the_amount_band_is_not_linked_and_a_rerun_plans_nothing()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        Guid fun = default, everyday = default;
        await app.WithDbAsync(async db =>
        {
            fun = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-fun")).Id;
            everyday = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-everyday")).Id;
        });
        await app.Api.Ok(app.Api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Theme park pass", amountCents = 10000, categoryId = fun, accountId = everyday, startDate = "2026-11-15",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 },
        }));
        // Outside the band first in the batch, so under the old rule it would have taken 15 November.
        app.X.Tx("acct-everyday", -4999, "2026-11-15", payee: "Theme Park", categoryId: "cat-fun", id: "tx-band-out");
        app.X.Tx("acct-everyday", -10000, "2026-11-16", payee: "Theme Park", categoryId: "cat-fun", id: "tx-band-in");

        await app.ImportOk();

        Transaction? outside = null, inside = null;
        await app.WithDbAsync(async db =>
        {
            outside = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:tx-band-out");
            inside = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:tx-band-in");
        });
        Assert.Null(outside!.ScheduledItemId);
        Assert.Equal(new DateOnly(2026, 11, 15), inside!.ScheduledDate);

        var rerun = await app.PreviewOk();
        Assert.Empty(rerun.GetProperty("items").EnumerateArray());
        foreach (var what in new[] { "created", "updated", "deleted" })
            Assert.Equal(0, rerun.Count("transactions", what));
    }
}
