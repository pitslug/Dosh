using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Budgeting.Api.Tests;

/// <summary>
/// Small helpers for driving the API from tests. Bodies are anonymous objects; responses are read as
/// <see cref="JsonElement"/> so tests check the exact field names the web client relies on.
/// All names and figures in tests are invented.
/// </summary>
/// <remarks>
/// Budget-data paths are written as they were before several budgets (<c>/api/accounts</c>, <c>/api/budget/2026-11</c>)
/// and <see cref="Url"/> puts them under <c>/api/budgets/{BudgetId}</c>: the default budget unless
/// <see cref="ForBudget"/> chose another. Any other path, including an explicit <c>/api/budgets/...</c>, is sent as it is.
/// </remarks>
public sealed class TestApi(HttpClient client, Guid? budgetId = null)
{
    /// <summary>The first path segments under <c>/api</c> that are budget data (docs/SPEC.md 4.10).</summary>
    public static readonly string[] BudgetRoots =
        ["accounts", "transactions", "valuations", "categories", "category-groups", "budget", "payees", "payee-rules", "scheduled-items", "ingest", "settings", "undo-steps", "loan-simulator", "loan-scenarios", "reports"];

    public HttpClient Client { get; } = client;

    public Guid BudgetId { get; } = budgetId ?? TestHost.DefaultBudgetId;

    /// <summary>The same client working in another budget.</summary>
    public TestApi ForBudget(Guid id) => new(Client, id);

    /// <summary>A budget-data path under this budget's prefix; anything else unchanged.</summary>
    public string Url(string url) => ForBudgetPath(url, BudgetId);

    public static string ForBudgetPath(string url, Guid budgetId)
    {
        if (!url.StartsWith("/api/", StringComparison.Ordinal)) return url;
        var rest = url["/api/".Length..];
        var end = rest.IndexOfAny(['/', '?']);
        var root = end < 0 ? rest : rest[..end];
        return BudgetRoots.Contains(root) ? $"/api/budgets/{budgetId}/{rest}" : url;
    }

    public Task<HttpResponseMessage> Post(string url, object? body) => Client.PostAsJsonAsync(Url(url), body);
    public Task<HttpResponseMessage> Patch(string url, object body) => Client.PatchAsJsonAsync(Url(url), body);
    public Task<HttpResponseMessage> Put(string url, object? body) => Client.PutAsJsonAsync(Url(url), body);
    public Task<HttpResponseMessage> Delete(string url) => Client.DeleteAsync(Url(url));

    /// <summary>A GET whose response the caller checks.</summary>
    public Task<HttpResponseMessage> GetResponse(string url) => Client.GetAsync(Url(url));

    /// <summary>Sends raw JSON, for bodies an anonymous object cannot express (such as a bare null).</summary>
    public Task<HttpResponseMessage> Send(HttpMethod method, string url, string json) =>
        Client.SendAsync(new HttpRequestMessage(method, Url(url)) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    public async Task<JsonElement> Ok(Task<HttpResponseMessage> request)
    {
        var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public async Task<JsonElement> Get(string url) => await Ok(Client.GetAsync(Url(url)));

    /// <summary>Asserts the status and that the body is problem details with a detail message; returns the detail.</summary>
    public static async Task<string> Problem(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        var detail = JsonDocument.Parse(text).RootElement.GetProperty("detail").GetString();
        Assert.False(string.IsNullOrWhiteSpace(detail));
        return detail!;
    }

    public async Task<Guid> CreateAccount(string name, string group = "cash", long openingCents = 0, string asAt = "2026-11-01",
        object? loan = null, string? trackingKind = null)
    {
        var account = await Ok(Post("/api/accounts", new { name, group, trackingKind, openingCents, asAt, loan }));
        return account.GetProperty("id").GetGuid();
    }

    public async Task<JsonElement> Account(Guid id)
    {
        var accounts = await Get("/api/accounts");
        return accounts.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id);
    }

    public async Task<Guid> CreateGroup(string name)
    {
        var group = await Ok(Post("/api/category-groups", new { name }));
        return group.GetProperty("id").GetGuid();
    }

    public async Task<Guid> CreateCategory(Guid groupId, string name, Guid? parentId = null)
    {
        var category = await Ok(Post("/api/categories", new { groupId, parentId, name }));
        return category.GetProperty("id").GetGuid();
    }

    /// <summary>A fresh group holding one new category; returns the category id.</summary>
    public async Task<Guid> NewCategory(string name) => await CreateCategory(await CreateGroup(name + " group"), name);

    public async Task<JsonElement> CreateTransaction(object body) => await Ok(Post("/api/transactions", body));

    /// <summary>
    /// Hides a category the one way there is (owner, 21 December 2026; <c>POST /budget/{month}/hide</c>), which clears it out from
    /// <paramref name="month"/> on first; a category holding no money is only hidden.
    /// </summary>
    public async Task<JsonElement> Hide(Guid categoryId, string month = "2026-11") => await Ok(Post($"/api/budget/{month}/hide", new { categoryId }));

    private Guid? _spending;

    /// <summary>
    /// A plain spending category for tests whose rows only need some category (everything needs one, SPEC 3).
    /// Created once per client, with a name of its own: a budget holds each category name once (docs/SPEC.md 4.9) and
    /// several clients may share one budget.
    /// </summary>
    public async Task<Guid> Spending() => _spending ??= await NewCategory($"General spending {Guid.NewGuid().ToString("N")[..8]}");

    public async Task<JsonElement> Transactions(Guid accountId, string query = "") =>
        (await Get($"/api/accounts/{accountId}/transactions{query}")).GetProperty("transactions");

    public async Task<JsonElement> Transaction(Guid accountId, Guid id) =>
        (await Transactions(accountId)).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id);

    public async Task<JsonElement> Ingest(Guid accountId, params object[] rows) =>
        await Ok(Post($"/api/ingest/accounts/{accountId}/transactions", new { source = "testbank", transactions = rows }));
}

public static class JsonElementExtensions
{
    public static Guid Id(this JsonElement e) => e.GetProperty("id").GetGuid();
    public static long Cents(this JsonElement e, string name) => e.GetProperty(name).GetInt64();
    public static string? Str(this JsonElement e, string name) => e.GetProperty(name).GetString();
}
