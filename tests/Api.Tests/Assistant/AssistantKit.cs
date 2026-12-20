using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Assistant;
using Budgeting.Api.Tests.Budgets;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>Shared arrangements for the AI assistant's tests (docs/SPEC.md 4.40). All names and figures are synthetic.</summary>
internal static class AssistantKit
{
    public const string Password = BudgetKit.Password;
    public const string Meta = "io.modelcontextprotocol/";

    public static string Root(Guid? budgetId = null) => $"/api/budgets/{budgetId ?? TestHost.DefaultBudgetId}/assistant";

    /// <summary>A real administrator with a password, and a client signed in as them.</summary>
    public static async Task<(Guid Id, HttpClient Client)> AdminAsync(TestHost host, string stem = "admin")
    {
        var id = await BudgetKit.AddUserAsync(host.Services, $"{stem}.{Guid.NewGuid().ToString("N")[..8]}", isAdmin: true, password: Password);
        return (id, TestHost.As(host.CreateClient(), id));
    }

    public static async Task<JsonNode> ViewAsync(HttpClient admin, Guid? budgetId = null) => JsonNode.Parse(await admin.GetStringAsync(Root(budgetId)))!;

    public static Task<HttpResponseMessage> MakeAsync(HttpClient admin, object body, Guid? budgetId = null) => admin.PostAsJsonAsync(Root(budgetId) + "/key", body);

    /// <summary>Turns the assistant on and gives the key and its id.</summary>
    public static async Task<(string Key, Guid KeyId)> TurnOnAsync(HttpClient admin, bool payees = false, Guid? budgetId = null)
    {
        var made = await OkAsync(MakeAsync(admin, new { includePayees = payees, mayChange = false, currentPassword = Password }, budgetId));
        return (made["key"]!.GetValue<string>(), made["assistant"]!["keyId"]!.GetValue<Guid>());
    }

    public static async Task<(string Key, Guid KeyId)> ReplaceAsync(HttpClient admin, Guid replaces)
    {
        var made = await OkAsync(MakeAsync(admin, new { replaces, currentPassword = Password }));
        return (made["key"]!.GetValue<string>(), made["assistant"]!["keyId"]!.GetValue<Guid>());
    }

    public static Task<HttpResponseMessage> PayeesAsync(HttpClient admin, Guid? keyId, bool include, string? password = null) =>
        admin.PutAsJsonAsync(Root() + "/payees", new { keyId, includePayees = include, currentPassword = password });

    public static async Task<JsonNode> OkAsync(Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    public static async Task AssertChangedAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal((HttpStatusCode.Conflict, "assistant_changed", "This was changed while you were looking at it. Nothing was saved."),
            (response.StatusCode, (string?)body["code"], (string?)body["detail"]));
    }

    /// <summary>A client with no sign-in of its own that does not follow redirects.</summary>
    public static HttpClient Outside(TestHost host) => host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>One POST to /mcp with exactly these headers and this text.</summary>
    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string? key, string body, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return client.SendAsync(request);
    }

    /// <summary>A request as a client of the two older versions sends it.</summary>
    public static Task<HttpResponseMessage> OlderAsync(HttpClient client, string key, string method, object? parameters = null) =>
        PostAsync(client, key, JsonSerializer.Serialize(parameters is null ? (object)new { jsonrpc = "2.0", id = 1, method } : new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
            (McpProtocol.VersionHeader, McpProtocol.Older[0]));

    /// <summary>The <c>_meta</c> a client of the newest version sends.</summary>
    public static JsonObject MetaOf(string version = McpProtocol.Modern) => new()
    {
        [Meta + "protocolVersion"] = version,
        [Meta + "clientInfo"] = new JsonObject { ["name"] = "test", ["version"] = "1" },
        [Meta + "clientCapabilities"] = new JsonObject(),
    };

    /// <summary>A request as a client of the newest version sends it.</summary>
    public static Task<HttpResponseMessage> ModernAsync(HttpClient client, string key, string method, JsonObject? parameters = null)
    {
        parameters ??= new JsonObject();
        parameters["_meta"] ??= MetaOf();
        List<(string, string)> headers = [(McpProtocol.VersionHeader, McpProtocol.Modern), (McpProtocol.MethodHeader, method)];
        if (parameters["name"] is { } name) headers.Add((McpProtocol.NameHeader, (string)name!));
        return PostAsync(client, key, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "a", ["method"] = method, ["params"] = parameters }.ToJsonString(), [.. headers]);
    }

    /// <summary>One tool's answer: its text and whether it is marked as an error.</summary>
    public static async Task<(string Text, bool IsError)> CallAsync(HttpClient client, string key, string tool, object? arguments = null)
    {
        var body = await OkAsync(OlderAsync(client, key, "tools/call", new { name = tool, arguments = arguments ?? new { } }));
        Assert.True(body["error"] is null, body.ToJsonString());
        return ((string)body["result"]!["content"]![0]!["text"]!, (bool?)body["result"]!["isError"] == true);
    }

    /// <summary>A tool's answer, read as JSON; fails when it is a refusal.</summary>
    public static async Task<JsonNode> ReadAsync(HttpClient client, string key, string tool, object? arguments = null)
    {
        var (text, isError) = await CallAsync(client, key, tool, arguments);
        Assert.False(isError, text);
        return JsonNode.Parse(text)!;
    }
}
