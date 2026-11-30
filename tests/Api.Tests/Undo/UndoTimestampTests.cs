using Budgeting.Api.Tests.Import;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// Postgres keeps timestamps to the microsecond, so every row is stored with its <c>CreatedAt</c> cut to whole
/// microseconds where it is made (docs/SPEC.md 4.14). Read straight from the database, with no image in between. Ingest and
/// account creation read the system clock, so several rows are checked: a value that happened to fall on a whole
/// microsecond is a one-in-ten chance each.
/// </summary>
public class UndoTimestampTests
{
    private static void AssertWholeMicroseconds(IEnumerable<Transaction> rows)
    {
        var list = rows.ToList();
        Assert.NotEmpty(list);
        Assert.All(list, r => Assert.True(r.CreatedAt.UtcTicks % 10 == 0, $"{r.Memo}: {r.CreatedAt.UtcTicks} is not a whole microsecond"));
    }

    [Fact]
    public async Task Rows_made_by_ingest_and_by_account_creation_are_stored_on_whole_microseconds()
    {
        using var app = new UndoApp();
        var accounts = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var account = await app.Api.CreateAccount($"Stamped {i}", openingCents: 1_000 + i, asAt: "2026-11-01");
            accounts.Add(account);
            await app.Api.Ingest(account, new { importId = $"stamp:{i}", date = "2026-11-10", amountCents = -10 - i, payeeName = "Stamp Shop" });
        }

        var rows = new List<Transaction>();
        await app.WithDbAsync(async db => rows = await db.Set<Transaction>().AsNoTracking().Where(t => accounts.Contains(t.AccountId)).ToListAsync());
        AssertWholeMicroseconds(rows.Where(r => r.IsStartingBalance));
        AssertWholeMicroseconds(rows.Where(r => r.ImportId != null));
    }

    [Fact]
    public async Task Rows_made_by_an_import_are_stored_on_whole_microseconds()
    {
        var clock = new SteppingClock(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero).AddTicks(1234567));
        using var app = new ImportApp(clock: clock) { X = ExportBuilder.Household() };
        await app.ImportOk();

        var rows = new List<Transaction>();
        await app.WithDbAsync(async db => rows = await db.Set<Transaction>().AsNoTracking().ToListAsync());
        AssertWholeMicroseconds(rows);
    }
}
