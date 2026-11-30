using System.Net;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// <see cref="Transaction.Revision"/> (SPEC 4.11): every save that changes a transaction moves it on by one, and of two
/// writers that loaded the same row the second to save is answered 409 "try again" with nothing saved. Races are
/// interleaved by hand: the other writer runs to completion at the moment the first starts to save.
/// </summary>
public class RevisionTests
{
    private sealed class App : IDisposable
    {
        public TestHost Host { get; } = new();
        public RaceBeforeSave Race { get; } = new();
        public TransactionSaveCounter Saves { get; } = new();
        public TestApi Api { get; }

        public App()
        {
            Host.Interceptors.Add(Race);
            Host.Interceptors.Add(Saves);
            Api = new TestApi(Host.CreateClient());
        }

        /// <summary>The next save that changes or deletes a transaction first lets <paramref name="other"/> finish.</summary>
        public void BeforeNextTransactionSave(Func<Task> other)
        {
            Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State is EntityState.Modified or EntityState.Deleted);
            Race.Race = other;
        }

        public async Task<Transaction?> RowAsync(Guid id)
        {
            Transaction? row = null;
            await Host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id));
            return row;
        }

        public async Task<Dictionary<Guid, int>> RevisionsAsync(Guid accountId)
        {
            var revisions = new Dictionary<Guid, int>();
            await Host.WithDbAsync(async db => revisions = await db.Set<Transaction>().Where(t => t.AccountId == accountId).ToDictionaryAsync(t => t.Id, t => t.Revision));
            return revisions;
        }

        public void Dispose() => Host.Dispose();
    }

    private static async Task<Guid> ClearedPurchaseAsync(App app, Guid account, string memo = "first") =>
        (await app.Api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -2000, categoryId = await app.Api.Spending(), cleared = true, memo })).Id();

    [Fact]
    public async Task A_new_row_starts_at_revision_zero_and_each_saved_change_adds_one()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Revision Cash");
        var id = await ClearedPurchaseAsync(app, account);
        Assert.Equal(0, (await app.RowAsync(id))!.Revision);

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "second" }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "third" }));

        Assert.Equal(2, (await app.RowAsync(id))!.Revision);
    }

    [Fact]
    public async Task Two_edits_of_one_transaction_at_once_the_second_to_save_is_refused_and_saves_nothing()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Two Editors Cash");
        var id = await ClearedPurchaseAsync(app, account);
        app.BeforeNextTransactionSave(async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "the other editor" })));

        var response = await app.Api.Patch($"/api/transactions/{id}", new { memo = "mine", amountCents = -9999 });

        Assert.True(app.Race.Ran);
        Assert.Contains("try again", await TestApi.Problem(response, HttpStatusCode.Conflict));
        var row = (await app.RowAsync(id))!;
        Assert.Equal(("the other editor", -2000L, 1), (row.Memo, row.AmountCents, row.Revision));
    }

    [Fact]
    public async Task An_edit_that_loses_to_a_reconcile_is_refused_and_the_row_stays_as_the_reconcile_left_it()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Edit Versus Reconcile");
        var id = await ClearedPurchaseAsync(app, account);
        app.BeforeNextTransactionSave(async () => await app.Api.Ok(app.Api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -2000 })));

        var response = await app.Api.Patch($"/api/transactions/{id}", new { memo = "too late" });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var row = (await app.RowAsync(id))!;
        Assert.Equal((TransactionState.Reconciled, "first"), (row.State, row.Memo));
    }

    [Fact]
    public async Task A_reconcile_that_loses_to_an_edit_is_refused_and_locks_nothing()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Reconcile Versus Edit");
        var id = await ClearedPurchaseAsync(app, account);
        app.BeforeNextTransactionSave(async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "edited first" })));

        var response = await app.Api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -2000 });

        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var row = (await app.RowAsync(id))!;
        Assert.Equal((TransactionState.Cleared, "edited first"), (row.State, row.Memo));
        Assert.Equal(JsonNull, (await app.Api.Account(account)).GetProperty("lastReconciledAt").ValueKind);
    }

    private const System.Text.Json.JsonValueKind JsonNull = System.Text.Json.JsonValueKind.Null;

    [Fact]
    public async Task A_delete_that_loses_to_an_edit_is_refused_and_the_row_stays_with_the_edit()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Delete Versus Edit");
        var id = await ClearedPurchaseAsync(app, account);
        app.BeforeNextTransactionSave(async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "kept by the edit" })));

        var response = await app.Api.Delete($"/api/transactions/{id}");

        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("kept by the edit", (await app.RowAsync(id))!.Memo);
    }

    /// <summary>EF Core refuses this case without the token (the update finds no row); it shows the answer is 409, not a 500.</summary>
    [Fact]
    public async Task An_edit_of_a_row_deleted_while_it_was_being_saved_is_answered_409_try_again()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Edit Versus Delete");
        var id = await ClearedPurchaseAsync(app, account);
        app.BeforeNextTransactionSave(async () => await app.Api.Ok(app.Api.Delete($"/api/transactions/{id}")));

        var response = await app.Api.Patch($"/api/transactions/{id}", new { memo = "nobody home" });

        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Null(await app.RowAsync(id));
    }

    [Fact]
    public async Task Editing_a_transfer_saves_once_and_moves_both_legs_on()
    {
        using var app = new App();
        var from = await app.Api.CreateAccount("Revision Transfer From");
        var to = await app.Api.CreateAccount("Revision Transfer To");
        var id = (await app.Api.CreateTransaction(new { accountId = from, date = "2026-11-05", amountCents = -5000, transferAccountId = to })).Id();
        app.Saves.Count = 0;

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { amountCents = -6000 }));

        Assert.Equal(1, app.Saves.Count);
        Assert.Equal(1, Assert.Single(await app.RevisionsAsync(from)).Value);
        Assert.Equal(1, Assert.Single(await app.RevisionsAsync(to)).Value);
    }

    [Fact]
    public async Task Editing_a_split_saves_once_and_moves_on_only_the_rows_it_changed()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Revision Split");
        var food = await app.Api.NewCategory("Revision Food");
        var fuel = await app.Api.NewCategory("Revision Fuel");
        var id = (await app.Api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -3000,
            splits = new[] { new { categoryId = food, amountCents = -2000 }, new { categoryId = fuel, amountCents = -1000 } },
        })).Id();
        app.Saves.Count = 0;

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "parent only" }));
        var afterMemo = await app.RevisionsAsync(account);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { date = "2026-11-06" }));
        var afterDate = await app.RevisionsAsync(account);

        Assert.Equal(2, app.Saves.Count);
        Assert.Equal(1, afterMemo[id]);
        Assert.All(afterMemo.Where(r => r.Key != id), r => Assert.Equal(0, r.Value));
        Assert.All(afterDate.Where(r => r.Key != id), r => Assert.Equal(1, r.Value));
        Assert.Equal(2, afterDate[id]);
    }

    [Fact]
    public async Task A_bulk_action_saves_once_and_moves_on_only_the_rows_it_changed()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Revision Bulk");
        var spending = await app.Api.Spending();
        var ids = new List<Guid>();
        foreach (var amount in new[] { -100, -200, -300 })
            ids.Add((await app.Api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = amount, categoryId = spending })).Id());
        app.Saves.Count = 0;

        await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = ids.Take(2), action = "clear" }));

        Assert.Equal(1, app.Saves.Count);
        var revisions = await app.RevisionsAsync(account);
        Assert.Equal((1, 1, 0), (revisions[ids[0]], revisions[ids[1]], revisions[ids[2]]));
    }

    [Fact]
    public async Task A_reconcile_with_a_balancing_row_saves_once_and_moves_on_only_what_it_locked()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Revision Reconcile");
        var cleared = await ClearedPurchaseAsync(app, account);
        var uncleared = (await app.Api.CreateTransaction(new { accountId = account, date = "2026-11-06", amountCents = -700, categoryId = await app.Api.Spending() })).Id();
        app.Saves.Count = 0;

        await app.Api.Ok(app.Api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -2500, addBalancingTransaction = true }));

        Assert.Equal(1, app.Saves.Count);
        var revisions = await app.RevisionsAsync(account);
        Assert.Equal(1, revisions[cleared]);
        Assert.Equal(0, revisions[uncleared]);
        Assert.Equal(0, Assert.Single(revisions, r => r.Key != cleared && r.Key != uncleared).Value);
    }

    [Fact]
    public async Task A_revision_held_from_an_earlier_read_refuses_a_save_after_someone_else_changed_the_row()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Held Revision");
        var id = await ClearedPurchaseAsync(app, account);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { memo = "changed since the read" }));

        await ImportKit.InScopeAsync(app.Host.Services, async (_, db) =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
            Revisions.Hold(db, row, revision: 0);
            row.Memo = "written on a stale read";
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        });
        Assert.Equal("changed since the read", (await app.RowAsync(id))!.Memo);
    }
}
