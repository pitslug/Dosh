using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The order of one group's open accounts is saved whole by <c>PUT /accounts/order</c> (docs/SPEC.md 4.32): exactly the
/// open accounts of the group, numbered 0, 1, 2 in the order sent, in one save; anything else is 409 <c>order_changed</c>
/// with nothing saved. Each test works in a budget of its own, because the list is the whole group. Invented names.
/// </summary>
public class AccountOrderTests(TestHost host) : IClassFixture<TestHost>
{
    public const string ChangedText = "Something changed while this order was saving. Try again.";

    private async Task<TestApi> NewBudgetAsync()
    {
        var api = new TestApi(host.CreateClient());
        return api.ForBudget(await BudgetKit.CreateBudgetAsync(api.Client, BudgetKit.Name("Order")));
    }

    /// <summary>The ids of the group's accounts in the order the list reads them.</summary>
    private static async Task<List<Guid>> ListedAsync(TestApi api, string group) =>
        (await api.Get("/api/accounts")).EnumerateArray().Where(a => a.Str("group") == group).Select(a => a.Id()).ToList();

    private async Task<Dictionary<Guid, int>> OrdersAsync(TestApi api)
    {
        var orders = new Dictionary<Guid, int>();
        await host.WithDbAsync(async db => orders = await db.Set<Account>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.SortOrder), api.BudgetId);
        return orders;
    }

    private static async Task AssertChangedAsync(HttpResponseMessage response)
    {
        Assert.Equal(ChangedText, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Contains("\"code\":\"order_changed\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_order_numbers_the_groups_open_accounts_in_the_order_sent_and_the_list_reads_them_so()
    {
        var api = await NewBudgetAsync();
        var a = await api.CreateAccount("Acacia");
        var b = await api.CreateAccount("Boronia");
        var c = await api.CreateAccount("Correa");
        var card = await api.CreateAccount("Daisy Card", group: "credit");

        var response = await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { c, a, b } });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([c, a, b], await ListedAsync(api, "cash"));
        var orders = await OrdersAsync(api);
        Assert.Equal((0, 1, 2), (orders[c], orders[a], orders[b]));
        Assert.Equal([card], await ListedAsync(api, "credit"));
    }

    [Fact]
    public async Task A_closed_account_is_not_in_its_groups_order_and_keeps_its_number()
    {
        var api = await NewBudgetAsync();
        var a = await api.CreateAccount("Acacia");
        var closed = await api.CreateAccount("Boronia");
        var c = await api.CreateAccount("Correa");
        await api.Ok(api.Post($"/api/accounts/{closed}/close", null));
        var before = (await OrdersAsync(api))[closed];

        Assert.Equal(HttpStatusCode.NoContent, (await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { c, a } })).StatusCode);

        Assert.Equal(before, (await OrdersAsync(api))[closed]);
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { a, closed, c } }));
    }

    [Fact]
    public async Task An_order_missing_an_account_repeating_one_or_naming_one_of_another_group_or_budget_is_409_and_saves_nothing()
    {
        var api = await NewBudgetAsync();
        var a = await api.CreateAccount("Acacia");
        var b = await api.CreateAccount("Boronia");
        var card = await api.CreateAccount("Daisy Card", group: "credit");
        var other = await NewBudgetAsync();
        var foreign = await other.CreateAccount("Elsewhere");
        var before = await OrdersAsync(api);

        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { b } }));
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { b, a, b } }));
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { b, b } }));
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { b, a, card } }));
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { b, a, foreign } }));
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { b, a, Guid.NewGuid() } }));
        await AssertChangedAsync(await api.Put("/api/accounts/order", new { group = "loan", ids = new[] { a } }));

        Assert.Equal(before, await OrdersAsync(api));
    }

    [Fact]
    public async Task An_order_with_no_ids_or_no_group_or_an_unknown_group_is_400()
    {
        var api = await NewBudgetAsync();
        var a = await api.CreateAccount("Acacia");

        await TestApi.Problem(await api.Put("/api/accounts/order", new { group = "cash", ids = Array.Empty<Guid>() }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Put("/api/accounts/order", new { group = "cash" }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Put("/api/accounts/order", new { ids = new[] { a } }), HttpStatusCode.BadRequest);
        Assert.Equal(Budgeting.Api.Logging.RequestLog.UnreadableDetail,
            await TestApi.Problem(await api.Put("/api/accounts/order", new { group = "savings", ids = new[] { a } }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Accounts_with_the_same_number_and_name_list_by_id_so_every_database_agrees()
    {
        var api = await NewBudgetAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++) ids.Add(await api.CreateAccount($"Twin {i}"));
        // Twins stored directly: six accounts with one number and one name, so only the id can order them.
        await host.WithDbAsync(async db =>
        {
            foreach (var a in await db.Set<Account>().Where(a => ids.Contains(a.Id)).ToListAsync()) { a.SortOrder = 3; a.Name = "Twin"; }
            await db.SaveChangesAsync();
        }, api.BudgetId);

        Assert.Equal(ids.Order().ToList(), await ListedAsync(api, "cash"));
    }

    [Fact]
    public async Task The_order_route_does_not_reach_an_accounts_own_routes()
    {
        var api = await NewBudgetAsync();
        var a = await api.CreateAccount("Acacia");

        Assert.Equal(HttpStatusCode.NoContent, (await api.Put("/api/accounts/order", new { group = "cash", ids = new[] { a } })).StatusCode);
        Assert.Equal("Acacia", (await api.Account(a)).Str("name"));
    }
}
