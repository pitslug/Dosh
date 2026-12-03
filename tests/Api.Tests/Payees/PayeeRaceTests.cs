using System.Net;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// Payee writes racing each other (docs/SPEC.md 4.12), interleaved by hand: the other request runs to completion at the
/// moment the first starts to save. A clash is answered 409, never 500. Routine writes to a payee never clash with each
/// other; only a rename, merge or delete of that payee does.
/// </summary>
public class PayeeRaceTests
{
    private sealed class App : IDisposable
    {
        public TestHost Host { get; } = new();
        public RaceBeforeSave Race { get; } = new();
        public TestApi Api { get; }

        public App()
        {
            Host.Interceptors.Add(Race);
            Api = new TestApi(Host.CreateClient());
        }

        public void BeforeSave(Func<Microsoft.EntityFrameworkCore.DbContext, bool> when, Func<Task> other)
        {
            Race.When = when;
            Race.Race = other;
        }

        public async Task<Guid> PayeeIdAsync(string name) =>
            (await Api.Get("/api/payees?query=" + Uri.EscapeDataString(name))).EnumerateArray().Single(p => p.Str("name") == name).Id();

        public async Task<Payee?> PayeeAsync(Guid id)
        {
            Payee? payee = null;
            await Host.WithDbAsync(async db => payee = await db.Set<Payee>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id));
            return payee;
        }

        public async Task<Transaction> RowAsync(Guid id)
        {
            Transaction? row = null;
            await Host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
            return row!;
        }

        public void Dispose() => Host.Dispose();
    }

    private static bool Adds<T>(Microsoft.EntityFrameworkCore.DbContext db) where T : class =>
        db.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Added);

    private static bool Changes<T>(Microsoft.EntityFrameworkCore.DbContext db) where T : class =>
        db.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Modified);

    private static bool Deletes<T>(Microsoft.EntityFrameworkCore.DbContext db) where T : class =>
        db.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Deleted);

    private static async Task<Guid> EntryAsync(TestApi api, Guid account, string payee, Guid category, string memo = "") =>
        (await api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -1000, payeeName = payee, categoryId = category, memo })).Id();

    [Fact]
    public async Task Two_entries_creating_the_same_new_payee_at_once_make_one_payee_and_the_loser_is_asked_to_try_again()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        app.BeforeSave(Adds<PayeeName>, async () => await EntryAsync(app.Api, account, "Racing Rosella", spending, "the other entry"));

        var response = await app.Api.Post("/api/transactions",
            new { accountId = account, date = "2026-11-05", amountCents = -1000, payeeName = "racing rosella", categoryId = spending, memo = "mine" });

        Assert.True(app.Race.Ran);
        Assert.Contains("try again", await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Single((await app.Api.Get("/api/payees?query=racing")).EnumerateArray());
        Assert.Equal(["the other entry"], (await app.Api.Transactions(account)).EnumerateArray().Select(t => t.Str("memo")).ToList());
    }

    [Fact]
    public async Task Two_entries_for_one_payee_with_different_categories_at_once_both_succeed()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var food = await app.Api.NewCategory("Race Food");
        var fuel = await app.Api.NewCategory("Race Fuel");
        var drinks = await app.Api.NewCategory("Race Drinks");
        await EntryAsync(app.Api, account, "Shared Shop", food);
        var shop = await app.PayeeIdAsync("Shared Shop");
        app.BeforeSave(Changes<Payee>, async () => await EntryAsync(app.Api, account, "Shared Shop", drinks, "the other entry"));

        await app.Api.Ok(app.Api.Post("/api/transactions",
            new { accountId = account, date = "2026-11-06", amountCents = -1000, payeeName = "Shared Shop", categoryId = fuel, memo = "mine" }));

        Assert.True(app.Race.Ran);
        Assert.Equal(3, (await app.Api.Transactions(account)).GetArrayLength());
        Assert.Equal(fuel, (await app.PayeeAsync(shop))!.LastCategoryId);
        Assert.Equal(0, (await app.PayeeAsync(shop))!.Revision);
    }

    [Fact]
    public async Task An_entry_changing_a_payees_category_after_a_rename_of_it_committed_is_refused()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var food = await app.Api.NewCategory("Race Food");
        var fuel = await app.Api.NewCategory("Race Fuel");
        await EntryAsync(app.Api, account, "Renamed Shop", food);
        var shop = await app.PayeeIdAsync("Renamed Shop");
        app.BeforeSave(Changes<Payee>, async () => await app.Api.Ok(app.Api.Patch($"/api/payees/{shop}", new { name = "Renamed Store" })));

        var response = await app.Api.Post("/api/transactions",
            new { accountId = account, date = "2026-11-06", amountCents = -1000, payeeName = "Renamed Shop", categoryId = fuel });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var payee = (await app.PayeeAsync(shop))!;
        Assert.Equal(("Renamed Store", (Guid?)food), (payee.Name, payee.LastCategoryId));
        Assert.Single((await app.Api.Transactions(account)).EnumerateArray());
    }

    [Fact]
    public async Task A_rename_that_saves_after_an_entry_changed_the_payees_category_succeeds_and_both_stay()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var food = await app.Api.NewCategory("Race Food");
        var fuel = await app.Api.NewCategory("Race Fuel");
        await EntryAsync(app.Api, account, "Entry First Shop", food);
        var shop = await app.PayeeIdAsync("Entry First Shop");
        app.BeforeSave(Adds<PayeeName>, async () => await EntryAsync(app.Api, account, "Entry First Shop", fuel));

        await app.Api.Ok(app.Api.Patch($"/api/payees/{shop}", new { name = "Entry Second Shop" }));

        Assert.True(app.Race.Ran);
        var payee = (await app.PayeeAsync(shop))!;
        Assert.Equal(("Entry Second Shop", (Guid?)fuel), (payee.Name, payee.LastCategoryId));
        Assert.Equal(2, (await app.Api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task A_merge_racing_an_edit_of_one_of_its_rows_is_refused_and_moves_nothing()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        var row = await EntryAsync(app.Api, account, "Merge From", spending);
        await EntryAsync(app.Api, account, "Merge Into", spending);
        var from = await app.PayeeIdAsync("Merge From");
        var into = await app.PayeeIdAsync("Merge Into");
        app.BeforeSave(Deletes<Payee>, async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "edited meanwhile" })));

        var response = await app.Api.Post($"/api/payees/{from}/merge", new { intoId = into });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal(("edited meanwhile", (Guid?)from), ((await app.RowAsync(row)).Memo, (await app.RowAsync(row)).PayeeId));
        Assert.NotNull(await app.PayeeAsync(from));
    }

    [Fact]
    public async Task A_merge_racing_a_reconcile_of_one_of_its_rows_is_refused_and_the_reconcile_stands()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        var row = (await app.Api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -1000, payeeName = "Reconcile From", categoryId = spending, cleared = true })).Id();
        await EntryAsync(app.Api, account, "Reconcile Into", spending);
        var from = await app.PayeeIdAsync("Reconcile From");
        var into = await app.PayeeIdAsync("Reconcile Into");
        app.BeforeSave(Deletes<Payee>, async () => await app.Api.Ok(app.Api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -1000 })));

        var response = await app.Api.Post($"/api/payees/{from}/merge", new { intoId = into });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var after = await app.RowAsync(row);
        Assert.Equal((TransactionState.Reconciled, (Guid?)from), (after.State, after.PayeeId));
    }

    [Fact]
    public async Task Merging_A_into_B_while_B_is_merged_into_C_is_refused()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        foreach (var name in new[] { "Chain A", "Chain B", "Chain C" }) await EntryAsync(app.Api, account, name, spending);
        var a = await app.PayeeIdAsync("Chain A");
        var b = await app.PayeeIdAsync("Chain B");
        var c = await app.PayeeIdAsync("Chain C");
        app.BeforeSave(Deletes<Payee>, async () => await app.Api.Ok(app.Api.Post($"/api/payees/{b}/merge", new { intoId = c })));

        var response = await app.Api.Post($"/api/payees/{a}/merge", new { intoId = b });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.NotNull(await app.PayeeAsync(a));
        Assert.Null(await app.PayeeAsync(b));
        Assert.Equal(2, (await app.Api.Transactions(account)).EnumerateArray().Count(t => t.Str("payeeName") == "Chain C"));
    }

    [Fact]
    public async Task Delete_unused_racing_an_entry_that_names_one_of_its_payees_is_refused_and_deletes_nothing()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        foreach (var name in new[] { "Idle Ibis", "Idle Ibex" })
            Assert.Equal(HttpStatusCode.OK, (await app.Api.Delete($"/api/transactions/{await EntryAsync(app.Api, account, name, spending)}")).StatusCode);
        var ibis = await app.PayeeIdAsync("Idle Ibis");
        var ibex = await app.PayeeIdAsync("Idle Ibex");
        // The entry leaves the payee's Revision as it was (it changes at most the suggested category), so only the foreign key catches it.
        // The order is pinned by the condition and Race.Ran: the race runs only inside delete unused's own save, once it has
        // chosen exactly both payees and before that save reaches the database, so the entry lands on Idle Ibis while it is stored.
        Guid? entered = null;
        app.BeforeSave(db => DeletedPayees(db).SetEquals([ibis, ibex]), async () =>
        {
            entered = (await app.Api.CreateTransaction(
                new { accountId = account, date = "2026-11-07", amountCents = -1000, payeeName = "Idle Ibis", memo = "entered meanwhile", categoryId = spending })).Id();
        });

        var response = await app.Api.Post("/api/payees/delete-unused", new { expectedCount = 2 });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.NotNull(await app.PayeeAsync(ibis));
        Assert.NotNull(await app.PayeeAsync(ibex));
        // The entry named the payee delete unused had chosen, by id, not a new payee of the same name.
        Assert.Equal(ibis, (await app.RowAsync(entered!.Value)).PayeeId);
        Assert.Equal(2, await NameCountAsync(app, ibis, ibex));
    }

    private static HashSet<Guid> DeletedPayees(Microsoft.EntityFrameworkCore.DbContext db) =>
        db.ChangeTracker.Entries<Payee>().Where(e => e.State == EntityState.Deleted).Select(e => e.Entity.Id).ToHashSet();

    private static async Task<int> NameCountAsync(App app, params Guid[] payees)
    {
        var n = 0;
        await app.Host.WithDbAsync(async db => n = await db.Set<PayeeName>().CountAsync(p => payees.Contains(p.PayeeId)));
        return n;
    }

    [Fact]
    public async Task Delete_unused_racing_a_rename_of_one_of_its_payees_is_refused_and_deletes_nothing()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        Assert.Equal(HttpStatusCode.OK, (await app.Api.Delete($"/api/transactions/{await EntryAsync(app.Api, account, "Idle Ibis", spending)}")).StatusCode);
        var ibis = await app.PayeeIdAsync("Idle Ibis");
        app.BeforeSave(Deletes<Payee>, async () => await app.Api.Ok(app.Api.Patch($"/api/payees/{ibis}", new { name = "Idle Ibis Renamed" })));

        var response = await app.Api.Post("/api/payees/delete-unused", new { expectedCount = 1 });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("Idle Ibis Renamed", (await app.PayeeAsync(ibis))!.Name);
    }

    [Fact]
    public async Task A_rename_racing_another_payee_taking_the_same_new_name_is_refused()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        await EntryAsync(app.Api, account, "First Name Taker", spending);
        await EntryAsync(app.Api, account, "Second Name Taker", spending);
        var first = await app.PayeeIdAsync("First Name Taker");
        var second = await app.PayeeIdAsync("Second Name Taker");
        app.BeforeSave(Adds<PayeeName>, async () => await app.Api.Ok(app.Api.Patch($"/api/payees/{second}", new { name = "Wanted Name" })));

        var response = await app.Api.Patch($"/api/payees/{first}", new { name = "WANTED name" });

        Assert.True(app.Race.Ran);
        Assert.Contains("try again", await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Equal("First Name Taker", (await app.PayeeAsync(first))!.Name);
        Assert.Equal("Wanted Name", (await app.PayeeAsync(second))!.Name);
    }

    [Fact]
    public async Task A_rename_racing_a_merge_of_the_same_payee_is_refused()
    {
        using var app = new App();
        var account = await app.Api.CreateAccount("Race Cash");
        var spending = await app.Api.Spending();
        await EntryAsync(app.Api, account, "Rename Me", spending);
        await EntryAsync(app.Api, account, "Merge Target", spending);
        var me = await app.PayeeIdAsync("Rename Me");
        var target = await app.PayeeIdAsync("Merge Target");
        app.BeforeSave(Adds<PayeeName>, async () => await app.Api.Ok(app.Api.Post($"/api/payees/{me}/merge", new { intoId = target })));

        var response = await app.Api.Patch($"/api/payees/{me}", new { name = "Renamed Meanwhile" });

        Assert.True(app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Null(await app.PayeeAsync(me));
        Assert.Empty((await app.Api.Get("/api/payees?query=renamed meanwhile")).EnumerateArray());
    }
}
