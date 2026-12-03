using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Shared arrangements for sign-in tests. All values are synthetic.</summary>
internal static class AuthTestKit
{
    public const string AdminUsername = "admin.one";
    public const string AdminPassword = "correct-horse-battery";

    public static TestHost NewHost(params (string Key, string Value)[] settings)
    {
        var host = new TestHost { UseTestAuth = false };
        foreach (var (key, value) in settings) host.Settings[key] = value;
        return host;
    }

    public static HttpClient NewClient(TestHost host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    public static Task<HttpResponseMessage> PostJson(HttpClient client, string path, object body) => client.PostAsJsonAsync(path, body);

    public static Task<HttpResponseMessage> PatchJson(HttpClient client, string path, object body) => client.PatchAsJsonAsync(path, body);

    /// <summary>Runs first-run setup and leaves <paramref name="client"/> signed in as the admin.</summary>
    public static async Task SetUpAdminAsync(HttpClient client)
    {
        var response = await PostJson(client, "/api/auth/setup", new { username = AdminUsername, displayName = "Admin One", password = AdminPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>Creates a user through the admin endpoint; <paramref name="admin"/> must be signed in as an admin.</summary>
    public static async Task<Guid> CreateUserAsync(HttpClient admin, string username, string password, bool isAdmin = false)
    {
        var response = await PostJson(admin, "/api/users", new { username, displayName = username, password, isAdmin, currentPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>();
        return created!.Id;
    }

    public static Task<HttpResponseMessage> Login(HttpClient client, string username, string password) =>
        PostJson(client, "/api/auth/login", new { username, password });

    /// <summary>
    /// <c>PUT /auth/settings</c> as the web form sends it: with the <c>version</c> the settings were just read with, unless
    /// <paramref name="body"/> names one itself. A client that cannot read the settings sends none.
    /// </summary>
    public static async Task<HttpResponseMessage> PutSettings(HttpClient client, object body)
    {
        var node = JsonSerializer.SerializeToNode(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        if (!node.ContainsKey("version"))
        {
            var read = await client.GetAsync("/api/auth/settings");
            if (read.IsSuccessStatusCode) node["version"] = JsonNode.Parse(await read.Content.ReadAsStringAsync())!["version"]?.DeepClone();
        }
        return await client.PutAsJsonAsync("/api/auth/settings", node);
    }

    public static async Task<T> InScopeAsync<T>(TestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }
}
