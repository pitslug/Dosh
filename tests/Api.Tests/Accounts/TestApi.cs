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
public sealed class TestApi(HttpClient client)
{
    public HttpClient Client { get; } = client;

    public Task<HttpResponseMessage> Post(string url, object? body) => Client.PostAsJsonAsync(url, body);
    public Task<HttpResponseMessage> Patch(string url, object body) => Client.PatchAsJsonAsync(url, body);
    public Task<HttpResponseMessage> Put(string url, object? body) => Client.PutAsJsonAsync(url, body);

    /// <summary>Sends raw JSON, for bodies an anonymous object cannot express (such as a bare null).</summary>
    public Task<HttpResponseMessage> Send(HttpMethod method, string url, string json) =>
        Client.SendAsync(new HttpRequestMessage(method, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    public async Task<JsonElement> Ok(Task<HttpResponseMessage> request)
    {
        var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public async Task<JsonElement> Get(string url) => await Ok(Client.GetAsync(url));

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

    private Guid? _spending;

    /// <summary>
    /// A plain spending category for tests whose rows only need some category (everything needs one, SPEC 3).
    /// Created once per client.
    /// </summary>
    public async Task<Guid> Spending() => _spending ??= await NewCategory("General spending");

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
