using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Import;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The YNAB importer landing a row on a provisional payee confirms it (docs/SPEC.md 4.12, "Provisional payees"): any path but
/// the bank feed that lands a row naming the payee does. The provisional payee is stored straight into the database, as the
/// bank feed would leave it. All data invented.
/// </summary>
public class ProvisionalPayeeImportTests
{
    private static async Task<Guid> ProvisionalAsync(ImportApp app, string name)
    {
        var payee = new Payee { Name = name, IsProvisional = true };
        await app.WithDbAsync(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Payee.Normalise(name) });
            await db.SaveChangesAsync();
        });
        return payee.Id;
    }

    private static async Task<Payee> PayeeAsync(ImportApp app, Guid id)
    {
        Payee? found = null;
        await app.WithDbAsync(async db => found = await db.Set<Payee>().AsNoTracking().SingleAsync(p => p.Id == id));
        return found!;
    }

    [Fact]
    public async Task An_import_landing_a_row_on_a_provisional_payee_confirms_it_and_leaves_one_it_does_not_name_provisional()
    {
        using var app = new ImportApp();
        var named = await ProvisionalAsync(app, "Bakery");
        var unnamed = await ProvisionalAsync(app, "Invented Unnamed Payee 0001");
        app.X = ExportBuilder.Household();

        await app.ImportOk();

        var bakery = await PayeeAsync(app, named);
        Assert.False(bakery.IsProvisional);
        Assert.Equal(0, bakery.Revision);
        Assert.True((await PayeeAsync(app, unnamed)).IsProvisional);
        var rows = 0;
        await app.WithDbAsync(async db => rows = await db.Set<Budgeting.Api.Transactions.Transaction>().CountAsync(t => t.PayeeId == named));
        Assert.True(rows > 0, "The import landed no row on the payee.");
    }
}
