using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A bulk delete reads the database a fixed number of times however many rows it removes: the other legs of its transfers,
/// the split lines, the tombstones already stored and the bank match records are each read once for the whole delete
/// (a query per row made a delete of 2,501 transfers take over half a minute). All names and figures are invented.
/// </summary>
public sealed class BulkDeleteCostTests
{
    [Fact]
    public async Task A_bulk_deletes_database_reads_do_not_grow_with_its_transfers_splits_imported_rows_or_matches()
    {
        var few = await ReadsOfBulkDeleteAsync(1);
        var many = await ReadsOfBulkDeleteAsync(6);

        Assert.Equal(few, many);
    }

    /// <summary>
    /// Seeds <paramref name="n"/> of each kind (a transfer, a split, an imported row with no tombstone, an imported row whose
    /// tombstone is already stored, a bank feed row matched with a typed one), deletes them all in one bulk delete, checks what
    /// went, and returns the number of reads the delete made.
    /// </summary>
    private static async Task<int> ReadsOfBulkDeleteAsync(int n)
    {
        var counter = new QueryCounter();
        using var app = new UndoApp(counter);
        var (firstCash, food) = await app.HouseholdAsync();
        // Each set of rows sits on accounts of its own, so a read per account grows with the larger size too.
        var cashes = new List<Guid> { firstCash };
        var savingses = new List<Guid>();
        for (var i = 0; i < n; i++)
        {
            if (i > 0) cashes.Add(await app.Api.CreateAccount($"Everyday {i}", openingCents: 0, asAt: "2026-11-01"));
            savingses.Add(await app.Api.CreateAccount($"Savings {i}", openingCents: 0, asAt: "2026-11-01"));
        }
        var ids = new List<Guid>();
        var legs = new List<Guid>();
        var day = new DateOnly(2026, 11, 9);
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < n; i++)
            {
                var cash = cashes[i];
                var savings = savingses[i];
                var at = DateTimeOffset.UnixEpoch.AddSeconds(10 * i);
                var pair = Guid.NewGuid();
                var leg = new Transaction { AccountId = cash, Date = day, AmountCents = -100, TransferAccountId = savings, TransferPairId = pair, CreatedAt = at };
                var other = new Transaction { AccountId = savings, Date = day, AmountCents = 100, TransferAccountId = cash, TransferPairId = pair, CreatedAt = at };
                db.AddRange(leg, other);
                // Hand-made: the other leg carries split lines of its own, which go with it, so a read per other leg's lines grows too.
                db.Add(new Transaction { AccountId = savings, Date = day, AmountCents = 40, CategoryId = food, SplitParentId = other.Id, CreatedAt = at.AddSeconds(1) });
                db.Add(new Transaction { AccountId = savings, Date = day, AmountCents = 60, CategoryId = food, SplitParentId = other.Id, CreatedAt = at.AddSeconds(2) });
                ids.Add(leg.Id);
                legs.Add(other.Id);

                var split = new Transaction { AccountId = cash, Date = day, AmountCents = -300, CreatedAt = at.AddSeconds(1) };
                db.Add(split);
                db.Add(new Transaction { AccountId = cash, Date = day, AmountCents = -100, CategoryId = food, SplitParentId = split.Id, CreatedAt = at.AddSeconds(2) });
                db.Add(new Transaction { AccountId = cash, Date = day, AmountCents = -200, CategoryId = food, SplitParentId = split.Id, CreatedAt = at.AddSeconds(3) });
                ids.Add(split.Id);

                var imported = new Transaction { AccountId = cash, Date = day, AmountCents = -400, CategoryId = food, ImportId = $"cost-new:{i}", CreatedAt = at.AddSeconds(4) };
                db.Add(imported);
                ids.Add(imported.Id);

                var buried = new Transaction { AccountId = cash, Date = day, AmountCents = -500, CategoryId = food, ImportId = $"cost-old:{i}", CreatedAt = at.AddSeconds(5) };
                db.Add(buried);
                db.Add(new ImportTombstone { AccountId = cash, ImportId = buried.ImportId });
                ids.Add(buried.Id);

                var matched = new Transaction
                {
                    AccountId = cash, Date = day, AmountCents = -600, CategoryId = food, ImportId = $"{FeedRows.ImportIdPrefix}cost-{i}", CreatedAt = at.AddSeconds(6),
                };
                db.Add(matched);
                db.Add(new BankMatch
                {
                    TransactionId = matched.Id, TypedDate = day, TypedState = TransactionState.Uncleared, BankDate = day, BankAmountCents = -600, BankPayeeName = "Corner shop",
                });
                ids.Add(matched.Id);
            }
            await db.SaveChangesAsync();
        });

        counter.Start();
        var answer = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids, action = "delete" }));
        counter.On = false;

        Assert.Equal(5 * n, answer.GetProperty("changed").GetInt32());
        Assert.Equal(5 * n, answer.GetProperty("deletedIds").GetArrayLength());
        await app.WithDbAsync(async db =>
        {
            var gone = ids.Concat(legs).ToList();
            Assert.Equal(0, await db.Set<Transaction>().CountAsync(t => gone.Contains(t.Id) || (t.SplitParentId != null && gone.Contains(t.SplitParentId.Value))));
            Assert.Equal(0, await db.Set<BankMatch>().CountAsync());
            // One tombstone for each imported row deleted: the ones already stored are not written twice.
            Assert.Equal(3 * n, await db.Set<ImportTombstone>().CountAsync(t => cashes.Contains(t.AccountId)));
        });
        return counter.Reads;
    }
}
