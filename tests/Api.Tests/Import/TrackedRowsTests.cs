using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// <see cref="TrackedRows"/>, the import apply's index of the rows it tracks, answers exactly as a walk over
/// <c>DbSet.Local</c> on the rows' current values would: rows being removed are left out, whether stored (Deleted) or added
/// and removed in the same unit of work (no longer tracked); a row is found under its current pair, not a former one; rows
/// tracked after the index began are found. All names and figures are invented.
/// </summary>
public class TrackedRowsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static Transaction Row(Guid account, string? importId = null, Guid? pair = null, Guid? parent = null) => new()
    {
        AccountId = account, Date = new DateOnly(2026, 11, 5), AmountCents = -100, ImportId = importId, TransferPairId = pair,
        SplitParentId = parent, CreatedAt = DateTimeOffset.UtcNow,
    };

    private static List<Transaction> Local(AppDbContext db, Func<Transaction, bool> match) =>
        db.Set<Transaction>().Local.Where(match).ToList();

    [Fact]
    public async Task A_row_added_and_removed_in_the_unit_of_work_is_found_by_nothing_as_the_tracker_would_say()
    {
        var account = await _api.CreateAccount("Tracked Added Cash");
        await host.WithDbAsync(async db =>
        {
            using var tracked = await TrackedRows.StartAsync(db, emptyBudget: false, CancellationToken.None);
            var pair = Guid.NewGuid();
            var row = Row(account, "tracked:added", pair);
            var line = Row(account, parent: row.Id);
            db.AddRange(row, line);
            Assert.Same(row, tracked.Imported(account, "tracked:added"));
            Assert.Equal([line], tracked.Lines(row.Id));

            db.Remove(row);
            db.Remove(line);

            Assert.Equal(EntityState.Detached, db.Entry(row).State);
            Assert.Empty(Local(db, t => t.ImportId == "tracked:added"));
            Assert.Null(tracked.Imported(account, "tracked:added"));
            Assert.Empty(tracked.Legs(pair));
            Assert.Empty(tracked.Lines(row.Id));
        });
    }

    [Fact]
    public async Task A_stored_row_being_removed_is_found_by_nothing_and_a_row_is_found_under_its_current_pair_only()
    {
        var cash = await _api.CreateAccount("Tracked Stored Cash", openingCents: 10_000);
        var savings = await _api.CreateAccount("Tracked Stored Savings");
        var created = await _api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -2_500, transferAccountId = savings });
        var id = created.Id();
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
            var pair = row.TransferPairId!.Value;
            using var tracked = await TrackedRows.StartAsync(db, emptyBudget: false, CancellationToken.None);
            // The other leg was not tracked: the start loads every leg of a tracked row's transfer.
            var leg = Assert.Single(tracked.Legs(pair), t => t.Id != id);
            Assert.True(tracked.PairLoaded(pair));

            var moved = Guid.NewGuid();
            row.TransferPairId = moved;
            leg.TransferPairId = moved;
            tracked.Paired(row, leg, fresh: true);
            Assert.Empty(tracked.Legs(pair));
            Assert.Equal(2, tracked.Legs(moved).Count());
            Assert.True(tracked.PairLoaded(moved));

            db.Remove(leg);
            Assert.Equal([row], tracked.Legs(moved));
            Assert.Equal(Local(db, t => t.TransferPairId == moved), tracked.Legs(moved).ToList());
        });
    }

    [Fact]
    public async Task Rows_names_and_tombstones_tracked_after_the_index_began_are_found_and_a_disposed_index_stops_following()
    {
        var account = await _api.CreateAccount("Tracked Later Cash");
        var stored = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-07", amountCents = -300, categoryId = await _api.Spending() })).Id();
        await host.WithDbAsync(async db =>
        {
            var tracked = await TrackedRows.StartAsync(db, emptyBudget: false, CancellationToken.None);
            // A stored row loaded after the start is not known to have all its lines tracked.
            await db.Set<Transaction>().SingleAsync(t => t.Id == stored);
            Assert.False(tracked.LinesLoaded(stored));
            db.Add(new ImportTombstone { AccountId = account, ImportId = "tracked:gone" });
            var payee = new Payee { Name = "Tracked Later Payee" };
            var name = new PayeeName { PayeeId = payee.Id, Name = payee.Name, NormalisedName = Payee.Normalise(payee.Name) };
            db.AddRange(payee, name);
            var added = Row(account, "tracked:later");
            db.Add(added);

            Assert.True(tracked.TombstoneAdded(account, "tracked:gone"));
            Assert.False(tracked.TombstoneAdded(account, "tracked:other"));
            Assert.Same(name, tracked.NameAdded(Payee.Normalise("tracked later payee")));
            Assert.Same(added, tracked.Imported(account, "tracked:later"));
            // A row this unit of work adds has no stored lines.
            Assert.True(tracked.LinesLoaded(added.Id));

            tracked.Dispose();
            db.Add(Row(account, "tracked:after"));
            Assert.Null(tracked.Imported(account, "tracked:after"));
        });
    }
}
