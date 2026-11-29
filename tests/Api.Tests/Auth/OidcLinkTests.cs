using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Connecting and disconnecting single sign-on, and the re-authentication round trip.</summary>
public class OidcLinkTests
{
    private static Task<HttpResponseMessage> Put(HttpClient client, object body) => client.PutAsJsonAsync("/api/auth/settings", body);

    private static async Task<string> SessionCookieAsync(AuthApp app, string username, string password)
    {
        var response = await Login(app.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") }), username, password);
        return response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(CookieSetup.CookieName + "=")).Split(';')[0];
    }

    private static Task<HttpResponseMessage> WithCookie(AuthApp app, string cookie, string path)
    {
        var client = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = new Uri("https://localhost") });
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", cookie);
        return client.SendAsync(request);
    }

    [Fact]
    public async Task Link_start_asks_for_a_fresh_sign_in_and_records_who_started_it_in_the_protected_state()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");

        var start = await admin.GetAsync("/api/auth/oidc/link/start?returnUrl=/settings");

        var query = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        Assert.Equal("0", query["max_age"]);
        var options = app.Service<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthNames.OidcScheme);
        var state = options.StateDataFormat.Unprotect(query["state"])!;
        Assert.Equal(OidcFlowMode.Link, OidcFlow.ModeOf(state));
        var startedBy = OidcFlow.StartedBy(state)!;
        Assert.Equal(me!.Id, startedBy.UserId);
        var stamp = await app.Db(db => db.Set<User>().Where(u => u.Id == me.Id).Select(u => u.SessionStamp).SingleAsync());
        Assert.Equal(stamp, startedBy.Stamp);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().GetAsync("/api/auth/oidc/link/start")).StatusCode);
    }

    [Fact]
    public async Task Connecting_attaches_the_identity_to_the_signed_in_user_ends_their_other_sessions_and_keeps_this_one()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var otherSession = await SessionCookieAsync(app, AdminUsername, AdminPassword);

        var callback = await app.RoundTripAsync(admin, "/api/auth/oidc/link/start?returnUrl=/settings", "admin-subject");

        Assert.Equal("/settings", callback.Headers.Location!.OriginalString);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.Equal(AdminUsername, me!.Username);
        var users = await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users");
        Assert.True(Assert.Single(users!).HasOidc);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookie(app, otherSession, "/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Connecting_an_identity_already_attached_to_someone_else_is_refused()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", "member-password-1");
        var member = app.Client();
        await Login(member, "member.one", "member-password-1");
        Assert.Equal("/", (await app.RoundTripAsync(member, "/api/auth/oidc/link/start", "shared-subject")).Headers.Location!.OriginalString);

        var callback = await app.RoundTripAsync(admin, "/api/auth/oidc/link/start?returnUrl=/settings", "shared-subject");

        Assert.Equal("/settings?error=oidc_link_in_use", callback.Headers.Location!.OriginalString);
        await app.Db(async db => Assert.Equal(memberId, (await db.Set<User>().SingleAsync(u => u.OidcSubject == "shared-subject")).Id));
    }

    [Fact]
    public async Task A_link_callback_arriving_in_another_users_session_is_refused_and_changes_no_one()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "member.one", "member-password-1");
        var browser = app.Client();
        await Login(browser, AdminUsername, AdminPassword);

        // Started as the admin, but by the time the provider sends the browser back it is signed in as the member.
        var callback = await app.RoundTripAsync(browser, "/api/auth/oidc/link/start", "some-subject",
            beforeCallback: () => Login(browser, "member.one", "member-password-1"));

        Assert.Equal("/?error=oidc_session_mismatch", callback.Headers.Location!.OriginalString);
        Assert.Equal("member.one", (await browser.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.OidcSubject != null)));
    }

    [Fact]
    public async Task Link_mode_never_resolves_or_creates_a_user_from_the_identity()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false"), ("OIDC_AUTO_CREATE", "true")));
        var identity = new OidcIdentity(StubProvider.Issuer, "subject-1", "someone", null);

        var result = await InScope(app, sp => sp.GetRequiredService<OidcLinkService>().LinkAsync(new OidcLinkAttempt(null, null, identity)));

        Assert.Equal(OidcRefusal.SessionMismatch, result.Refusal);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync()));
    }

    [Fact]
    public async Task Link_is_refused_when_the_session_stamp_has_changed_since_it_started()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        var stale = new SessionUser(me!.Id, "an-old-stamp");

        var result = await InScope(app, sp => sp.GetRequiredService<OidcLinkService>()
            .LinkAsync(new OidcLinkAttempt(stale, stale, new OidcIdentity(StubProvider.Issuer, "subject-1", null, null))));

        Assert.Equal(OidcRefusal.SessionMismatch, result.Refusal);
    }

    [Fact]
    public async Task Disconnecting_is_refused_when_it_would_leave_the_user_no_way_to_sign_in()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var client = app.Client();
        await app.RoundTripAsync(client, "/api/auth/oidc/start", "first-subject");

        var response = await client.PostAsJsonAsync("/api/auth/oidc/unlink", new { });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Disconnecting_needs_the_current_password_and_then_removes_the_link()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await app.RoundTripAsync(admin, "/api/auth/oidc/link/start", "admin-subject");

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/auth/oidc/unlink", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/auth/oidc/unlink", new { currentPassword = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.OidcSubject != null)));
    }

    [Fact]
    public async Task A_single_sign_on_only_admin_makes_a_sensitive_change_after_re_authenticating_and_not_before()
    {
        var clock = new ManualClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var admin = app.Client();
        await app.RoundTripAsync(admin, "/api/auth/oidc/start", "admin-subject");

        var before = await Put(admin, new { oidc = new { label = "Fine", autoCreate = true } });
        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        Assert.Equal("oidc", (string?)JsonNode.Parse(await before.Content.ReadAsStringAsync())!["freshSignIn"]);

        var reauth = await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start?returnUrl=/settings", "admin-subject", authTime: clock.Now);
        Assert.Equal("/settings", reauth.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { oidc = new { autoCreate = true } })).StatusCode);

        clock.Now += TimeSpan.FromMinutes(6);
        Assert.Equal(HttpStatusCode.Forbidden, (await Put(admin, new { oidc = new { autoCreate = false } })).StatusCode);
    }

    [Fact]
    public async Task Re_authentication_asks_for_max_age_0_and_refuses_an_old_sign_in_time()
    {
        var clock = new ManualClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var admin = app.Client();
        await app.RoundTripAsync(admin, "/api/auth/oidc/start", "admin-subject");
        Assert.Equal("0", QueryHelpers.ParseQuery((await admin.GetAsync("/api/auth/oidc/reauth/start")).Headers.Location!.Query)["max_age"]);

        var reauth = await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start?returnUrl=/settings", "admin-subject", authTime: clock.Now.AddMinutes(-30));

        Assert.Equal("/settings?error=oidc_reauth_not_fresh", reauth.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await Put(admin, new { oidc = new { autoCreate = true } })).StatusCode);
    }

    [Fact]
    public async Task Re_authenticating_as_a_different_identity_is_refused()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var admin = app.Client();
        await app.RoundTripAsync(admin, "/api/auth/oidc/start", "admin-subject");

        var reauth = await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start", "someone-else");

        Assert.Equal("/?error=oidc_reauth_mismatch", reauth.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await Put(admin, new { oidc = new { autoCreate = true } })).StatusCode);
    }

    private static async Task<T> InScope<T>(AuthApp app, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }
}
