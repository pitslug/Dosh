using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>Shared arrangements for the several-budgets tests (docs/SPEC.md 4.10). All names are synthetic.</summary>
internal static partial class BudgetKit
{
    public const string Password = "budget-test-password";

    /// <summary>As the API writes JSON: camelCase names and enums as camelCase strings.</summary>
    public static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new Budgeting.Api.Infrastructure.EnumWordsConverter() },
    };

    public static async Task<List<BudgetsFeature.BudgetView>> BudgetsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<BudgetsFeature.BudgetView>>("/api/budgets", Json))!;

    public static async Task<BudgetsFeature.BudgetView> ReadBudgetAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<BudgetsFeature.BudgetView>(Json))!;

    /// <summary>Creates a budget through the admin endpoint and returns its id.</summary>
    public static async Task<Guid> CreateBudgetAsync(HttpClient admin, string name)
    {
        var response = await admin.PostAsJsonAsync("/api/budgets", new { name });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!["id"]!.GetValue<Guid>();
    }

    /// <summary>A unique budget name, so tests sharing a host never collide.</summary>
    public static string Name(string stem) => $"{stem} {Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Adds a real user row (for the test sign-in header), optionally with a password for fresh sign-in.</summary>
    public static async Task<Guid> AddUserAsync(IServiceProvider services, string username, bool isAdmin = false, string? password = null)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new User
        {
            DisplayName = username,
            IsAdmin = isAdmin,
            PasswordHash = password is null ? null : scope.ServiceProvider.GetRequiredService<PasswordHasher>().Hash(password),
        };
        user.SetUsername(username);
        db.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>One entry of a <c>budgets</c> list in a request (docs/SPEC.md 4.39).</summary>
    public static object Edit(Guid budgetId) => new { budgetId, access = "edit" };

    /// <inheritdoc cref="Edit"/>
    public static object View(Guid budgetId) => new { budgetId, access = "view" };

    public static async Task GrantAsync(IServiceProvider services, Guid userId, Guid budgetId, bool canEdit = true)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Add(new BudgetAccess { UserId = userId, BudgetId = budgetId, CanEdit = canEdit });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// The status and body of a response with its <c>traceId</c> removed and every given id (and any other GUID in an
    /// error message) replaced, so a refusal about one id can be compared with a refusal about another.
    /// </summary>
    public static async Task<string> RefusalAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (!string.IsNullOrEmpty(text) && text.TrimStart().StartsWith('{'))
        {
            var node = JsonNode.Parse(text)!.AsObject();
            node.Remove("traceId");
            text = node.ToJsonString();
        }
        return $"{(int)response.StatusCode} {AnyGuid().Replace(text, "<id>")}";
    }

    /// <summary>A response body with every GUID replaced, for comparing two budgets' figures.</summary>
    public static string WithoutIds(string json) => AnyGuid().Replace(json, "<id>");

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex AnyGuid();
}
