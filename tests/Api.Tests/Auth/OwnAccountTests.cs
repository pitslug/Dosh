using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.InviteKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Your own account, <c>PATCH /auth/me</c>, and when each person last signed in (docs/SPEC.md 4.1b).</summary>
public class OwnAccountTests
{
    private const string MemberPassword = "member-likes-limes-1";

    private static async Task<(AuthApp App, HttpClient Admin, HttpClient Member, Guid MemberId)> StartAsync(ManualClock? clock = null, params (string, string)[] settings)
    {
        var app = AuthApp.Start(clock: clock, settings: settings);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var member = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Login(member, "member.one", MemberPassword)).StatusCode);
        return (app, admin, member, memberId);
    }

    private static Task<HttpResponseMessage> PatchMe(HttpClient client, object body) => PatchJson(client, "/api/auth/me", body);

    [Fact]
    public async Task A_user_changes_their_own_name_without_a_fresh_sign_in_and_nobody_else_changes()
    {
        var (app, admin, member, _) = await StartAsync();
        await using var _ = app;

        var response = await PatchMe(member, new { displayName = "  Member Renamed  " });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = (await response.Content.ReadFromJsonAsync<AuthEndpoints.MeResponse>())!;
        Assert.Equal(("member.one", "Member Renamed"), (me.Username, me.DisplayName));
        Assert.Equal("Admin One", (await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.DisplayName);
        Assert.Equal(HttpStatusCode.BadRequest, (await PatchMe(member, new { displayName = " " })).StatusCode);
    }

    [Fact]
    public async Task Changing_your_own_password_needs_a_fresh_sign_in()
    {
        var (app, _, member, _) = await StartAsync();
        await using var _ = app;

        var none = await PatchMe(member, new { password = "a-new-member-likes-limes" });
        Assert.Equal(HttpStatusCode.Forbidden, none.StatusCode);
        Assert.Equal("password", (string?)JsonNode.Parse(await none.Content.ReadAsStringAsync())!["freshSignIn"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await PatchMe(member, new { password = "a-new-member-likes-limes", currentPassword = "wrong-password" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PatchMe(member, new { password = "a-new-member-likes-limes", currentPassword = MemberPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), "member.one", "a-new-member-likes-limes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(app.Client(), "member.one", MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task A_stolen_session_cookie_alone_cannot_change_the_password()
    {
        var (app, _, _, _) = await StartAsync();
        await using var _ = app;
        var stolen = await SessionCookieAsync(app, "member.one", MemberPassword);

        var response = await SendWithCookie(app, stolen, HttpMethod.Patch, "/api/auth/me", new { password = "attacker-password" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), "member.one", MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task The_request_is_all_or_nothing_so_a_failed_password_proof_leaves_the_name_alone()
    {
        var (app, _, member, _) = await StartAsync();
        await using var _ = app;

        var response = await PatchMe(member, new { displayName = "Should Not Stick", password = "a-new-member-likes-limes", currentPassword = "wrong-password" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("member.one", (await member.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.DisplayName);
        Assert.Equal(HttpStatusCode.BadRequest, (await PatchMe(member, new { displayName = "Also Not", password = "short" })).StatusCode);
        Assert.Equal("member.one", (await member.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.DisplayName);
    }

    [Fact]
    public async Task Nothing_sent_to_your_own_account_can_clear_a_password()
    {
        var (app, _, member, _) = await StartAsync();
        await using var _ = app;

        Assert.Equal(HttpStatusCode.OK, (await PatchMe(member, new { password = (string?)null, displayName = "Still Has One" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PatchMe(member, new { password = "", currentPassword = MemberPassword })).StatusCode);

        Assert.True((await member.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.HasPassword);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), "member.one", MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task A_new_password_ends_the_users_other_sessions_and_keeps_this_one()
    {
        var (app, _, member, _) = await StartAsync();
        await using var _ = app;
        var other = await SessionCookieAsync(app, "member.one", MemberPassword);

        Assert.Equal(HttpStatusCode.OK, (await PatchMe(member, new { password = "a-new-member-likes-limes", currentPassword = MemberPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWithCookie(app, other, HttpMethod.Get, "/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Your_own_account_cannot_change_role_username_or_disabled()
    {
        var (app, _, member, memberId) = await StartAsync();
        await using var _ = app;

        var response = await PatchMe(member, new { isAdmin = true, username = "new.name", isDisabled = true, displayName = "Member" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await app.Db(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.Id == memberId);
            Assert.Equal(("member.one", false, false, "Member"), (user.Username, user.IsAdmin, user.IsDisabled, user.DisplayName));
        });
    }

    [Fact]
    public async Task Setting_your_own_password_is_refused_while_password_sign_in_is_off()
    {
        var (app, _, member, _) = await StartAsync(null, AuthApp.EnvOidc());
        await using var _ = app;
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));

        var response = await PatchMe(member, new { password = "a-new-member-likes-limes", currentPassword = MemberPassword });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchMe(member, new { displayName = "Name Only" })).StatusCode);
    }

    [Fact]
    public async Task Your_own_account_needs_a_session()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());

        Assert.Equal(HttpStatusCode.Unauthorized, (await PatchMe(app.Client(), new { displayName = "Nobody" })).StatusCode);
    }

    [Fact]
    public async Task Last_signed_in_moves_on_each_of_the_four_sign_ins_and_on_nothing_else()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc());
        var admin = app.Client();
        async Task<DateTimeOffset?> AdminLastAsync() => (await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.LastSignedInAt;
        Task<DateTimeOffset?> LastOfAsync(string username) =>
            app.Db(db => db.Set<User>().Where(u => u.Username == username).Select(u => u.LastSignedInAt).SingleAsync());

        // 1. First-run set-up.
        var setUpAt = clock.Now;
        await AuthApp.SetUpAdminAsync(admin);
        Assert.Equal(setUpAt, await AdminLastAsync());

        // 2. A password sign-in.
        clock.Now += TimeSpan.FromMinutes(1);
        var passwordAt = clock.Now;
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), AdminUsername, AdminPassword)).StatusCode);
        Assert.Equal(passwordAt, await AdminLastAsync());

        // Not a link, a re-authentication or a password change.
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal("/", (await app.LinkAsync(admin, AdminPassword, "admin-subject")).Headers.Location!.OriginalString);
        Assert.Equal(passwordAt, await AdminLastAsync());
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal("/", (await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start", "admin-subject", authTime: clock.Now)).Headers.Location!.OriginalString);
        Assert.Equal(passwordAt, await AdminLastAsync());
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.OK, (await PatchMe(admin, new { password = "another-admin-likes-limes", currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(passwordAt, await AdminLastAsync());

        // 3. A single-sign-on sign-in.
        clock.Now += TimeSpan.FromMinutes(1);
        var ssoAt = clock.Now;
        var elsewhere = app.Client();
        Assert.Equal("/", (await app.RoundTripAsync(elsewhere, "/api/auth/oidc/start", "admin-subject")).Headers.Location!.OriginalString);
        Assert.Equal(ssoAt, await AdminLastAsync());

        // Not a refused sign-in.
        var created = await PostJson(admin, "/api/users", new { username = "member.one", displayName = "Member", password = MemberPassword, isAdmin = false, currentPassword = "another-admin-likes-limes" });
        var memberId = (await created.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>())!.Id;
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{memberId}", new { isDisabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(app.Client(), "member.one", MemberPassword)).StatusCode);
        Assert.Null(await LastOfAsync("member.one"));

        // 4. Accepting an invite.
        clock.Now += TimeSpan.FromMinutes(1);
        var acceptAt = clock.Now;
        var invite = await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "Joiner", isAdmin = false, currentPassword = "another-admin-likes-limes" });
        var token = (await invite.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!.Token;
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), token, "joiner.one")).StatusCode);
        Assert.Equal(acceptAt, await LastOfAsync("joiner.one"));
        Assert.Equal(ssoAt, await AdminLastAsync());
    }

    [Fact]
    public async Task A_refused_single_sign_on_sign_in_does_not_move_last_signed_in()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var member = app.Client();
        await Login(member, "member.one", MemberPassword);
        await app.LinkAsync(member, MemberPassword, "member-subject");
        var before = await app.Db(db => db.Set<User>().Where(u => u.Id == memberId).Select(u => u.LastSignedInAt).SingleAsync());
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{memberId}", new { isDisabled = true })).StatusCode);

        var callback = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "member-subject");

        Assert.Equal("/login?error=oidc_disabled", callback.Headers.Location!.OriginalString);
        Assert.Equal(before, await app.Db(db => db.Set<User>().Where(u => u.Id == memberId).Select(u => u.LastSignedInAt).SingleAsync()));
    }
}
