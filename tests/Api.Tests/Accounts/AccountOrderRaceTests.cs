using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// An account order is judged on the group's open accounts as the write read them, and holds every one of them at its
/// tokens (<see cref="Account.IsClosed"/>, <see cref="Account.Group"/>) in its one save, even one whose number does not
/// change (docs/SPEC.md 4.32): so an account closed between the read and the save makes the order answer 409
/// <c>order_changed</c> with nothing saved. Interleaved by hand at the order's save. Each test has its own database.
/// Invented names.
/// </summary>
public sealed class AccountOrderRaceTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    private async Task<Dictionary<Guid, int>> OrdersAsync()
    {
        var orders = new Dictionary<Guid, int>();
        await _app.WithDbAsync(async db => orders = await db.Set<Account>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.SortOrder));
        return orders;
    }

    private static bool OrderSaving(Microsoft.EntityFrameworkCore.DbContext db) =>
        db.ChangeTracker.Entries<Account>().Any(e => e.State == EntityState.Modified && e.Property(a => a.SortOrder).IsModified);

    [Fact]
    public async Task An_account_closed_after_the_order_read_it_makes_the_order_409_with_nothing_saved_even_when_its_number_stays()
    {
        var first = await Api.CreateAccount("Acacia");
        var second = await Api.CreateAccount("Boronia");
        var third = await Api.CreateAccount("Correa");
        var before = await OrdersAsync();
        // The close lands as the order saves. It is written through the order's own context (one sqlite connection is shared
        // by every request in the test host, so a second transaction cannot run beside it); a close committed by another
        // connection looks the same to the order's update.
        AppDbContext? orderDb = null;
        _app.Race.When = db => { orderDb = (AppDbContext)db; return OrderSaving(db); };
        _app.Race.Race = () => orderDb!.Set<Account>().Where(a => a.Id == first).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsClosed, true));

        // The first account keeps its number 0; only the other two change.
        var response = await Api.Put("/api/accounts/order", new { group = "cash", ids = new[] { first, third, second }, from = new[] { first, second, third } });

        Assert.True(_app.Race.Ran);
        Assert.Equal(AccountOrderTests.ChangedText, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Contains("\"code\":\"order_changed\"", await response.Content.ReadAsStringAsync());
        Assert.Equal(before, await OrdersAsync());
    }

    /// <summary>The same race through the endpoints: needs two connections, so Postgres only (CI).</summary>
    [Budgets.PostgresFact]
    public async Task An_account_closed_by_another_request_before_the_order_saves_makes_the_order_409_and_the_close_stands()
    {
        var first = await Api.CreateAccount("Acacia");
        var second = await Api.CreateAccount("Boronia");
        var third = await Api.CreateAccount("Correa");
        var before = await OrdersAsync();
        HttpStatusCode? closed = null;
        _app.Race.When = OrderSaving;
        _app.Race.Race = async () => closed = (await Api.Post($"/api/accounts/{first}/close", null)).StatusCode;

        var response = await Api.Put("/api/accounts/order", new { group = "cash", ids = new[] { first, third, second }, from = new[] { first, second, third } });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, closed);
        Assert.Equal(AccountOrderTests.ChangedText, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.True((await Api.Account(first)).GetProperty("isClosed").GetBoolean());
        Assert.Equal(before, await OrdersAsync());
    }

    [Fact]
    public async Task An_order_runs_serialisable()
    {
        var first = await Api.CreateAccount("Acacia");
        _app.Levels.Clear();

        await Api.Ok(Api.Put("/api/accounts/order", new { group = "cash", ids = new[] { first }, from = new[] { first } }));

        Assert.Contains(System.Data.IsolationLevel.Serializable, _app.Levels.Seen);
    }
}
