using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// A row the import holds is written at its first save only to check and lock it (SPEC 4.11): a held row the apply leaves
/// as it is keeps its revision, and a row it changes rises once, so a holder of the unchanged row (an undo step, another
/// plan) is not told it changed. All data is invented.
/// </summary>
public class ImportHeldRevisionTests
{
    private static async Task<Transaction> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + sourceId));
        return row!;
    }

    [Fact]
    public async Task The_transfer_leg_an_import_holds_but_leaves_unchanged_keeps_its_revision_and_the_changed_leg_rises_once()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var cashSide = app.X.Transactions.Single(t => t.AccountId == "acct-everyday" && t.TransferAccountId == "acct-savings").Id!;
        var savingsSide = app.X.Transactions.Single(t => t.AccountId == "acct-savings" && t.TransferAccountId == "acct-everyday").Id!;
        var cashBefore = await RowAsync(app, cashSide);
        var savingsBefore = await RowAsync(app, savingsSide);

        app.X.Set(savingsSide, nameof(YnabTransaction.Memo), "savings memo from the source");
        var preview = await app.PreviewOk();
        Assert.Equal(1, preview.Count("transactions", "updated"));
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        var cashAfter = await RowAsync(app, cashSide);
        var savingsAfter = await RowAsync(app, savingsSide);
        Assert.Equal((cashBefore.Memo, cashBefore.Revision), (cashAfter.Memo, cashAfter.Revision));
        Assert.Equal(("savings memo from the source", savingsBefore.Revision + 1), (savingsAfter.Memo, savingsAfter.Revision));
    }
}
