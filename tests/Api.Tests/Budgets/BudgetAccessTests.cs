using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Budgets;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>Who may see a budget (docs/SPEC.md 4.10). Members are real user rows signed in by the test header.</summary>
public class BudgetAccessTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _admin = new(host.CreateClient());

    private HttpClient As(Guid userId) => TestHost.As(host.CreateClient(), userId);

    /// <summary>Every budget-data route, with its parameters filled and a body that binds.</summary>
    private List<(HttpMethod Method, string Path)> EveryBudgetRoute(Guid budgetId) =>
        host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/budgets/{budgetId}", StringComparison.Ordinal) == true)
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => (new HttpMethod(m),
                System.Text.RegularExpressions.Regex.Replace(e.RoutePattern.RawText!.Replace("{budgetId}", budgetId.ToString()), @"\{[A-Za-z]+:guid\}", _ => Guid.NewGuid().ToString())
                    .Replace("{month}", "2026-11"))))
            .ToList();

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (method != HttpMethod.Get) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        return client.SendAsync(request);
    }

    private static async Task AssertBudgetNotFoundAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{what}: {(int)response.StatusCode} {text}");
        Assert.Equal(BudgetAccessFilter.NotFoundCode, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
    }

    private static async Task<List<Guid>> VisibleAsync(HttpClient client) =>
        (await BudgetKit.BudgetsAsync(client)).Select(b => b.Id).ToList();

    [Fact]
    public async Task A_member_sees_a_budget_only_while_a_row_gives_it_to_them()
    {
        var budget = await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Members"));
        var member = await BudgetKit.AddUserAsync(host.Services, "member." + Guid.NewGuid().ToString("N")[..6]);
        var client = As(member);

        var routes = EveryBudgetRoute(budget);
        Assert.NotEmpty(routes);
        foreach (var (method, path) in routes) await AssertBudgetNotFoundAsync(await SendAsync(client, method, path), $"{method} {path}");
        Assert.Empty(await VisibleAsync(client));

        await BudgetKit.GrantAsync(host.Services, member, budget);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/budgets/{budget}/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/budgets/{budget}/budget/2026-11")).StatusCode);
        Assert.Equal([budget], await VisibleAsync(client));

        await host.WithDbAsync(async db => await db.Set<BudgetAccess>().Where(a => a.UserId == member).ExecuteDeleteAsync());
        await AssertBudgetNotFoundAsync(await client.GetAsync($"/api/budgets/{budget}/accounts"), "after the row was removed");
        Assert.Empty(await VisibleAsync(client));
    }

    [Fact]
    public async Task An_admin_sees_every_budget_with_no_row()
    {
        var budget = await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Admin sees"));
        var admin = await BudgetKit.AddUserAsync(host.Services, "admin." + Guid.NewGuid().ToString("N")[..6], isAdmin: true);
        var client = As(admin);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/budgets/{budget}/accounts")).StatusCode);
        Assert.Contains(budget, await VisibleAsync(client));
        Assert.Contains(TestHost.DefaultBudgetId, await VisibleAsync(client));
    }

    [Fact]
    public async Task No_access_no_such_budget_and_a_malformed_id_get_the_same_404_body()
    {
        var hidden = await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Hidden"));
        var member = await BudgetKit.AddUserAsync(host.Services, "member." + Guid.NewGuid().ToString("N")[..6]);
        var client = As(member);
        var transactionId = Guid.NewGuid();

        // A route whose handler takes another id too, with a body that would bind.
        Task<HttpResponseMessage> Patch(string budget) =>
            client.PatchAsJsonAsync($"/api/budgets/{budget}/transactions/{transactionId}", new { memo = "changed" });

        var noAccess = await Patch(hidden.ToString());
        var noSuchBudget = await Patch(Guid.NewGuid().ToString());
        var malformed = await Patch("not-a-budget");
        await AssertBudgetNotFoundAsync(noAccess, "no access");
        var expected = await WithoutTraceAsync(noAccess);
        Assert.Equal(expected, await WithoutTraceAsync(noSuchBudget));
        Assert.Equal(expected, await WithoutTraceAsync(malformed));

        // An admin gets the same answer for a budget that does not exist and a malformed id.
        await AssertBudgetNotFoundAsync(await _admin.Client.GetAsync($"/api/budgets/{Guid.NewGuid()}/accounts"), "admin, no such budget");
        await AssertBudgetNotFoundAsync(await _admin.Client.GetAsync("/api/budgets/nonsense/accounts"), "admin, malformed");
    }

    [Fact]
    public async Task Ingest_into_one_budgets_account_through_another_budgets_route_is_404()
    {
        var account = await _admin.CreateAccount("Ingest Home Cash");
        var other = _admin.ForBudget(await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Ingest elsewhere")));
        var response = await other.Post($"/api/ingest/accounts/{account}/transactions",
            new { source = "testbank", transactions = new[] { new { importId = "x:1", date = "2026-11-10", amountCents = -100 } } });
        await TestApi.Problem(response, HttpStatusCode.NotFound);
        Assert.Equal(0, (await _admin.Transactions(account)).GetArrayLength()); // nothing was ingested
    }

    private static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("traceId");
        return $"{(int)response.StatusCode} {node.ToJsonString()}";
    }
}
