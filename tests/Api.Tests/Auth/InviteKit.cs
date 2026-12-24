using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Shared arrangements for invite tests. All values are synthetic.</summary>
internal static class InviteKit
{
    public const string NewPassword = "new-person-likes-limes";

    public static async Task<(Guid Id, string Token)> CreateInviteAsync(HttpClient admin, string displayName = "New Person", bool isAdmin = false)
    {
        var response = await admin.PostAsJsonAsync("/api/users/invites", new { displayName, isAdmin, currentPassword = AuthTestKit.AdminPassword });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!;
        return (created.Invite.Id, created.Token);
    }

    public static async Task<string> RenewAsync(HttpClient admin, Guid id)
    {
        var response = await admin.PostAsJsonAsync($"/api/users/invites/{id}/renew", new { currentPassword = AuthTestKit.AdminPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!.Token;
    }

    public static Task<HttpResponseMessage> Lookup(HttpClient client, string? token) =>
        client.PostAsJsonAsync("/api/auth/invites/lookup", new { token });

    public static Task<HttpResponseMessage> Accept(HttpClient client, string? token, string username, string password = NewPassword, string? displayName = null) =>
        client.PostAsJsonAsync("/api/auth/invites/accept", new { token, username, displayName, password });

    public static Task<HttpResponseMessage> JoinStart(HttpClient client, string? token, string username, string? displayName = null) =>
        client.PostAsJsonAsync("/api/auth/invites/oidc/start", new { token, username, displayName });

    /// <summary>A problem body with its per-request <c>traceId</c> removed, so two refusals can be compared.</summary>
    public static async Task<string> ProblemWithoutTraceAsync(HttpResponseMessage response)
    {
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    /// <summary>A session cookie for this user, issued on a client that does not keep it, as if stolen.</summary>
    public static async Task<string> SessionCookieAsync(AuthApp app, string username, string password)
    {
        var response = await AuthTestKit.Login(Bare(app), username, password);
        return response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(CookieSetup.CookieName + "=")).Split(';')[0];
    }

    public static HttpClient Bare(AuthApp app) =>
        app.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") });

    public static Task<HttpResponseMessage> SendWithCookie(AuthApp app, string cookie, HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("Cookie", cookie);
        return Bare(app).SendAsync(request);
    }

    /// <summary>
    /// Runs <paramref name="act"/> with an <see cref="InviteService"/> on its own database context, and runs
    /// <paramref name="race"/> (another request) at the moment that context starts to save: after every check the
    /// service makes, before its writes reach the database. Interleaves two requests by hand, with no timing.
    /// </summary>
    public static Task<T> WithRaceBeforeSaveAsync<T>(AuthApp app, Func<Task> race, Func<InviteService, Task<T>> act) =>
        WithRaceBeforeSaveAsync(app, race, (service, _) => act(service));

    /// <summary>As above, also handing over the racing context itself, for code that saves through it directly.</summary>
    public static async Task<T> WithRaceBeforeSaveAsync<T>(AuthApp app, Func<Task> race, Func<InviteService, AppDbContext, Task<T>> act)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        // The host's own context type: sqlite's is SqliteAppDbContext, bound to its own options (docs/SPEC.md 4.33).
        await using AppDbContext db = scope.ServiceProvider.GetService<DbContextOptions<SqliteAppDbContext>>() is { } sqlite
            ? new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>(sqlite).AddInterceptors(new BeforeFirstSave(race)).Options)
            : new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>())
                .AddInterceptors(new BeforeFirstSave(race)).Options);
        var service = new InviteService(db, scope.ServiceProvider.GetRequiredService<TimeProvider>(), NullLogger<InviteService>.Instance, new SettingsVersionHold());
        return await act(service, db);
    }

    private sealed class BeforeFirstSave(Func<Task> action) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await action();
            }
            return result;
        }
    }

    /// <summary>A clock on a whole second near the real time, so values survive any database's precision and cookies stay unexpired.</summary>
    public static ManualClock WholeSecondClock() => new() { Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) };
}
