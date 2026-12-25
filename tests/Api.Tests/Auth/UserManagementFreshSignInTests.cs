using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// User management changes that add a way in (a new user, a password, admin rights, re-enabling) need the acting
/// admin's fresh sign-in, so a stolen admin cookie alone cannot create or take over an account.
/// </summary>
public class UserManagementFreshSignInTests
{
    private static async Task<string> FreshSignInNeeded(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        return (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["freshSignIn"] ?? "";
    }

    [Fact]
    public async Task Creating_a_user_without_the_current_password_is_refused_and_creates_nothing()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);

        var response = await PostJson(admin, "/api/users", new { username = "intruder", displayName = "Intruder", password = "intruder-likes-limes-1", isAdmin = true });

        Assert.Equal("password", await FreshSignInNeeded(response));
        await host.WithDbAsync(async db => Assert.Equal(1, await db.Set<User>().CountAsync()));
    }

    [Fact]
    public async Task Setting_a_password_granting_admin_or_re_enabling_without_proof_is_refused()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true })).StatusCode); // taking away needs none

        Assert.Equal("password", await FreshSignInNeeded(await PatchJson(admin, $"/api/users/{id}", new { password = "taken-over-pass-1" })));
        Assert.Equal("password", await FreshSignInNeeded(await PatchJson(admin, $"/api/users/{id}", new { isAdmin = true })));
        Assert.Equal("password", await FreshSignInNeeded(await PatchJson(admin, $"/api/users/{id}", new { isDisabled = false })));

        await host.WithDbAsync(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.Id == id);
            Assert.Equal((false, true), (user.IsAdmin, user.IsDisabled));
        });
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{id}", new { isDisabled = false, isAdmin = true, currentPassword = AdminPassword })).StatusCode);
    }

    [Fact]
    public async Task A_wrong_current_password_is_logged_with_the_user_and_address_only_and_counts_against_the_sign_in_throttle()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        const string wrong = "wrong-guess-password";

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++)
            Assert.Equal("password", await FreshSignInNeeded(await PostJson(admin, "/api/users",
                new { username = "guess.user", displayName = "Guess", password = "guess-likes-limes-1", currentPassword = wrong })));
        var limited = await PostJson(admin, "/api/users", new { username = "guess.user", displayName = "Guess", password = "guess-likes-limes-1", currentPassword = AdminPassword });

        // Five wrong proofs use up the attempts for this person at this address: even the right password now waits.
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        var refused = app.Logs.Lines.Where(l => l.Contains("Fresh sign-in proof refused", StringComparison.Ordinal)).ToList();
        Assert.Equal(LoginThrottle.MaxFailuresPerUsernameAndAddress, refused.Count);
        Assert.All(refused, l => Assert.Contains(me!.Id.ToString(), l, StringComparison.Ordinal));
        Assert.Contains(app.Logs.Lines, l => l.Contains("Fresh sign-in proof throttled " + me!.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(wrong, app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain(AdminUsername, app.Logs.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Renaming_demoting_and_disabling_need_no_fresh_sign_in()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1", isAdmin: true);

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{id}", new { displayName = "Member One" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{id}", new { isAdmin = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true })).StatusCode);
    }

    [Fact]
    public async Task An_admin_changing_their_own_password_must_give_the_current_one_and_stays_signed_in()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");

        Assert.Equal("password", await FreshSignInNeeded(await PatchJson(admin, $"/api/users/{me!.Id}", new { password = "brand-new-password" })));
        Assert.Equal("password", await FreshSignInNeeded(await PatchJson(admin, $"/api/users/{me.Id}", new { password = "brand-new-password", currentPassword = "not-the-password" })));
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{me.Id}", new { password = "brand-new-password", currentPassword = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(NewClient(host), AdminUsername, "brand-new-password")).StatusCode);
    }

    [Fact]
    public async Task Wrong_current_passwords_in_user_management_are_counted_by_the_throttle()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await PostJson(admin, "/api/users", new { username = "new.one", displayName = "New", password = "new-crates-of-limes", isAdmin = false, currentPassword = "guess-" + i })).StatusCode);

        var blocked = await PostJson(admin, "/api/users", new { username = "new.one", displayName = "New", password = "new-crates-of-limes", isAdmin = false, currentPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task A_stolen_admin_cookie_cannot_set_the_admins_password_or_create_an_admin()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var signIn = await Login(host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }), AdminUsername, AdminPassword);
        var stolen = signIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(CookieSetup.CookieName + "=")).Split(';')[0];
        var attacker = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        attacker.DefaultRequestHeaders.Add("Cookie", stolen);
        var me = await attacker.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"); // the session is valid

        Assert.Equal(HttpStatusCode.Forbidden, (await PatchJson(attacker, $"/api/users/{me!.Id}", new { password = "attacker-chosen-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostJson(attacker, "/api/users", new { username = "backdoor", displayName = "Backdoor", password = "attacker-chosen-1", isAdmin = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(NewClient(host), AdminUsername, "attacker-chosen-1")).StatusCode);
    }

    [Fact]
    public async Task Me_reports_whether_the_user_has_a_password_and_a_link_under_the_current_issuer()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.Equal((true, false), (me!.HasPassword, me.HasOidc));

        await app.SetRowsAsync((AuthSettingKeys.OidcIssuer, StubProvider.Issuer), (AuthSettingKeys.OidcClientId, StubProvider.ClientId));
        await app.LinkAsync(admin, AdminPassword, "admin-subject");
        me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.Equal((true, true), (me!.HasPassword, me.HasOidc));

        await app.SetRowsAsync((AuthSettingKeys.OidcIssuer, "https://second.example.test"));
        me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.False(me!.HasOidc);
    }
}
