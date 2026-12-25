using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.InviteKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Invites (docs/SPEC.md 4.1b): making them, and accepting them with a password.</summary>
public class InviteTests
{
    [Fact]
    public async Task An_admin_creates_an_invite_and_the_token_is_given_once_with_only_its_hash_stored()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var (id, token) = await CreateInviteAsync(admin, "Sam Person", isAdmin: true);

        Assert.Equal(43, token.Length); // 32 bytes as unpadded base64url
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
        var stored = await app.Db(db => db.Set<Invite>().SingleAsync(i => i.Id == id));
        Assert.NotEqual(token, stored.TokenHash);
        Assert.Equal(InviteService.HashToken(token), stored.TokenHash);
        Assert.Equal(stored.CreatedAt + TimeSpan.FromDays(7), stored.ExpiresAt);
        var list = await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites");
        var listed = Assert.Single(list!);
        Assert.Equal((id, "Sam Person", true, false), (listed.Id, listed.DisplayName, listed.IsAdmin, listed.IsExpired));
        Assert.DoesNotContain(token, await admin.GetStringAsync("/api/users/invites"));
    }

    [Fact]
    public async Task The_invite_list_is_newest_first_and_admin_only()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        await CreateInviteAsync(admin, "First");
        clock.Now += TimeSpan.FromMinutes(1);
        await CreateInviteAsync(admin, "Second");

        var list = await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites");

        Assert.Equal(["Second", "First"], list!.Select(i => i.DisplayName));
        var member = app.Client();
        await Login(member, "member.one", "member-likes-limes-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/users/invites")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/users/invites", new { displayName = "X", isAdmin = true, currentPassword = "member-likes-limes-1" })).StatusCode);
    }

    [Fact]
    public async Task Accepting_an_invite_creates_the_user_with_its_role_signs_them_in_and_consumes_it()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, token) = await CreateInviteAsync(admin, "Sam Person", isAdmin: true);
        var browser = app.Client();

        var lookup = await Lookup(browser, token);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var info = (await lookup.Content.ReadFromJsonAsync<InviteEndpoints.LookupResponse>())!;
        Assert.Equal(("Sam Person", "SamPerson", true, false), (info.DisplayName, info.SuggestedUsername, info.PasswordEnabled, info.OidcEnabled));

        Assert.Equal(HttpStatusCode.NoContent, (await Accept(browser, token, "sam.p", displayName: "Sam P")).StatusCode);

        var me = (await browser.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!;
        Assert.Equal(("sam.p", "Sam P", true, true), (me.Username, me.DisplayName, me.IsAdmin, me.HasPassword));
        Assert.NotNull(me.LastSignedInAt);
        await app.Db(async db => Assert.False(await db.Set<Invite>().AnyAsync(i => i.Id == id)));
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), "sam.p", NewPassword)).StatusCode);
    }

    [Fact]
    public async Task The_suggested_username_comes_from_the_name_with_a_number_until_free_or_user_if_nothing_survives()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "Alex", "member-likes-limes-1");
        await CreateUserAsync(admin, "Alex-2", "member-likes-limes-1");
        var (_, alex) = await CreateInviteAsync(admin, "Alex");
        var (_, symbols) = await CreateInviteAsync(admin, "!!! ???");

        var a = await (await Lookup(app.Client(), alex)).Content.ReadFromJsonAsync<InviteEndpoints.LookupResponse>();
        var s = await (await Lookup(app.Client(), symbols)).Content.ReadFromJsonAsync<InviteEndpoints.LookupResponse>();

        Assert.Equal("Alex-3", a!.SuggestedUsername);
        Assert.Equal("user", s!.SuggestedUsername);
    }

    [Fact]
    public async Task Unknown_expired_used_and_cancelled_tokens_all_get_the_same_404_from_every_anonymous_endpoint()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc());
        var anon = app.Client();
        // Before set-up there is no administrator, so nothing can be a valid invite.
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(anon, InviteService.NewToken())).StatusCode);

        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, used) = await CreateInviteAsync(admin, "Used");
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), used, "used.one")).StatusCode);
        var (cancelledId, cancelled) = await CreateInviteAsync(admin, "Cancelled");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/invites/{cancelledId}")).StatusCode);
        var (_, expired) = await CreateInviteAsync(admin, "Expired");
        clock.Now += TimeSpan.FromDays(7);

        string? expected = null;
        foreach (var token in new[] { InviteService.NewToken(), expired, used, cancelled, "", new string('a', 500) })
        {
            clock.Now += TimeSpan.FromMinutes(16); // a fresh throttle window for each token, so only the answer is compared
            foreach (var response in new[] { await Lookup(anon, token), await Accept(anon, token, "some.one"), await JoinStart(anon, token, "some.one") })
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                var body = await ProblemWithoutTraceAsync(response);
                expected ??= body;
                Assert.Equal(expected, body);
            }
        }
        Assert.Contains(InviteEndpoints.InvalidDetail, expected);
    }

    [Fact]
    public async Task An_invite_from_an_administrator_who_is_no_longer_an_enabled_administrator_cannot_be_accepted()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "admin.two", "admin-two-likes-limes", isAdmin: true);
        var second = app.Client();
        await Login(second, "admin.two", "admin-two-likes-limes");
        var demoted = await CreateInviteFromAsync(second, "admin-two-likes-limes", "From demoted");
        var disabled = await CreateInviteFromAsync(second, "admin-two-likes-limes", "From disabled");

        // Change the creator directly, as a concurrent demotion could, so the invites are still there.
        await app.Db(async db => { (await db.Set<User>().SingleAsync(u => u.Username == "admin.two")).IsAdmin = false; await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), demoted, "via.demoted")).StatusCode);

        await app.Db(async db => { var u = await db.Set<User>().SingleAsync(u => u.Username == "admin.two"); u.IsAdmin = true; u.IsDisabled = true; await db.SaveChangesAsync(); });
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), disabled, "via.disabled")).StatusCode);

        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.Username.StartsWith("via."))));
    }

    [Fact]
    public async Task Demoting_or_disabling_an_administrator_deletes_every_invite_they_created()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var twoId = await CreateUserAsync(admin, "admin.two", "admin-two-likes-limes", isAdmin: true);
        var threeId = await CreateUserAsync(admin, "admin.three", "admin-three-likes-limes", isAdmin: true);
        var two = app.Client();
        await Login(two, "admin.two", "admin-two-likes-limes");
        var three = app.Client();
        await Login(three, "admin.three", "admin-three-likes-limes");
        var fromTwo = await CreateInviteFromAsync(two, "admin-two-likes-limes", "From two");
        var fromThree = await CreateInviteFromAsync(three, "admin-three-likes-limes", "From three");
        var (_, fromOne) = await CreateInviteAsync(admin, "From one");

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isAdmin = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{threeId}", new { isDisabled = true })).StatusCode);

        await app.Db(async db =>
        {
            var left = await db.Set<Invite>().Select(i => i.DisplayName).ToListAsync();
            Assert.Equal(["From one"], left);
        });
        // Even made an administrator again, the old links stay dead.
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isAdmin = true, currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(app.Client(), fromTwo)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(app.Client(), fromThree)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), fromOne)).StatusCode);
    }

    [Fact]
    public async Task Two_concurrent_accepts_of_one_invite_create_one_user()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);

        var loser = await WithRaceBeforeSaveAsync(app,
            race: async () => Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), token, "first.taker")).StatusCode),
            act: async service =>
            {
                var invite = await service.FindUsableAsync(token, default);
                Assert.NotNull(invite); // both requests saw a usable invite
                return await service.CreateAccountAsync(invite.Id, invite.TokenHash, "second.taker", "Second", null, null, default);
            });

        Assert.Equal(InviteOutcome.InviteInvalid, loser.Outcome);
        Assert.Null(loser.User);
        await app.Db(async db =>
        {
            Assert.True(await db.Set<User>().AnyAsync(u => u.Username == "first.taker"));
            Assert.False(await db.Set<User>().AnyAsync(u => u.Username == "second.taker"));
            Assert.False(await db.Set<Invite>().AnyAsync());
        });
    }

    [Fact]
    public async Task An_accept_that_loses_the_username_to_another_request_leaves_the_invite_usable()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);

        var result = await WithRaceBeforeSaveAsync(app,
            race: () => CreateUserAsync(admin, "contested.name", "member-likes-limes-1"),
            act: async service =>
            {
                var invite = await service.FindUsableAsync(token, default);
                return await service.CreateAccountAsync(invite!.Id, invite.TokenHash, "contested.name", "Contested", null, null, default);
            });

        Assert.Equal(InviteOutcome.UsernameTaken, result.Outcome);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), token, "free.name")).StatusCode);
    }

    [Fact]
    public async Task A_renew_racing_an_accept_never_yields_an_account_from_the_old_token()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, oldToken) = await CreateInviteAsync(admin);
        string? newToken = null;

        var result = await WithRaceBeforeSaveAsync(app,
            race: async () => newToken = await RenewAsync(admin, id),
            act: async service =>
            {
                var invite = await service.FindUsableAsync(oldToken, default);
                return await service.CreateAccountAsync(invite!.Id, invite.TokenHash, "old.token", "Old", null, null, default);
            });

        Assert.Equal(InviteOutcome.InviteInvalid, result.Outcome);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.Username == "old.token")));
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), oldToken, "old.token.again")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), newToken, "new.token")).StatusCode);
    }

    [Fact]
    public async Task A_renewed_invites_old_token_fails_and_the_new_one_works()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, oldToken) = await CreateInviteAsync(admin);

        var newToken = await RenewAsync(admin, id);

        Assert.NotEqual(oldToken, newToken);
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(app.Client(), oldToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), oldToken, "old.way")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), newToken, "new.way")).StatusCode);
    }

    [Fact]
    public async Task An_expired_invite_stays_listed_can_be_renewed_and_cannot_be_accepted()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, token) = await CreateInviteAsync(admin);

        clock.Now += TimeSpan.FromDays(7);

        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), token, "too.late")).StatusCode);
        var listed = Assert.Single((await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites"))!);
        Assert.True(listed.IsExpired);

        var renewed = await admin.PostAsJsonAsync($"/api/users/invites/{id}/renew", new { currentPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        var body = (await renewed.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!;
        Assert.False(body.Invite.IsExpired);
        Assert.Equal(clock.Now + TimeSpan.FromDays(7), body.Invite.ExpiresAt);
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), token, "too.late")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), body.Token, "on.time")).StatusCode);
    }

    [Fact]
    public async Task Creating_or_renewing_an_invite_removes_invites_more_than_30_days_past_expiry_and_reading_removes_nothing()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateInviteAsync(admin, "Long gone");
        clock.Now += TimeSpan.FromDays(20);
        await CreateInviteAsync(admin, "Recently lapsed");
        clock.Now += TimeSpan.FromDays(18); // "Long gone" expired 31 days ago, "Recently lapsed" 11 days ago

        Assert.Equal(2, (await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites"))!.Count);
        await CreateInviteAsync(admin, "New");

        var names = (await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites"))!.Select(i => i.DisplayName);
        Assert.Equal(["New", "Recently lapsed"], names);
    }

    [Fact]
    public async Task Cancelling_an_invite_needs_no_fresh_sign_in_and_an_unknown_id_is_404()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, token) = await CreateInviteAsync(admin);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/users/invites/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/users/invites/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/users/invites/{id}/renew", new { currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task An_invite_cannot_be_created_or_renewed_without_a_fresh_sign_in()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, token) = await CreateInviteAsync(admin);

        var create = await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "No proof", isAdmin = true });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal("password", (string?)JsonNode.Parse(await create.Content.ReadAsStringAsync())!["freshSignIn"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "Wrong", isAdmin = true, currentPassword = "not-my-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/users/invites/{id}/renew", new { })).StatusCode);

        // A stolen session cookie alone: no password, no re-authentication.
        var stolen = await SessionCookieAsync(app, AdminUsername, AdminPassword);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCookie(app, stolen, HttpMethod.Post, "/api/users/invites", new { displayName = "Thief", isAdmin = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCookie(app, stolen, HttpMethod.Post, $"/api/users/invites/{id}/renew", new { })).StatusCode);

        await app.Db(async db => Assert.Equal(1, await db.Set<Invite>().CountAsync()));
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode); // the refused renew changed nothing
    }

    [Fact]
    public async Task A_single_sign_on_only_admin_creates_an_invite_only_after_re_authenticating()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var admin = app.Client();
        await app.RoundTripAsync(admin, "/api/auth/oidc/start", "admin-subject");

        var before = await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "Later", isAdmin = false });
        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        Assert.Equal("oidc", (string?)JsonNode.Parse(await before.Content.ReadAsStringAsync())!["freshSignIn"]);

        await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start?returnUrl=/settings", "admin-subject", authTime: clock.Now);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "Later", isAdmin = false })).StatusCode);
    }

    [Fact]
    public async Task An_invalid_name_on_an_invite_is_400()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var response = await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "  ", isAdmin = false, currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Accepting_with_a_password_while_password_sign_in_is_off_is_refused()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));

        var lookup = await (await Lookup(app.Client(), token)).Content.ReadFromJsonAsync<InviteEndpoints.LookupResponse>();
        var response = await Accept(app.Client(), token, "no.password");

        Assert.False(lookup!.PasswordEnabled);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task A_taken_username_is_409_and_does_not_consume_the_invite()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        Assert.Equal(HttpStatusCode.Conflict, (await Accept(browser, token, AdminUsername.ToUpperInvariant())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(browser, token, "free.name")).StatusCode);
    }

    [Fact]
    public async Task Invalid_username_name_or_password_on_accept_is_400_and_does_not_consume_the_invite()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);

        Assert.Equal(HttpStatusCode.BadRequest, (await Accept(app.Client(), token, "")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Accept(app.Client(), token, "has space")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Accept(app.Client(), token, "fine.name", displayName: " ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Accept(app.Client(), token, "fine.name", password: "short")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task An_invalid_token_never_runs_a_password_hash()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var gate = app.Service<PasswordHashingGate>();
        var before = gate.Admitted;

        Assert.Equal(HttpStatusCode.NotFound, (await Accept(app.Client(), InviteService.NewToken(), "some.one")).StatusCode);

        Assert.Equal(before, gate.Admitted);
    }

    [Fact]
    public async Task Accept_and_single_sign_on_start_refuse_a_signed_in_browser_but_lookup_still_answers()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);

        var accept = await Accept(admin, token, "while.signed.in");
        var start = await JoinStart(admin, token, "while.signed.in");

        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
        Assert.Contains(InviteEndpoints.SignOutFirstDetail, await accept.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(admin, token)).StatusCode);
        Assert.Equal(AdminUsername, (await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.Username == "while.signed.in")));
    }

    [Fact]
    public async Task A_stale_session_cookie_counts_as_not_signed_in_when_accepting()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();
        await Login(browser, AdminUsername, AdminPassword);
        // The admin changes their password elsewhere, which ends the browser's session.
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, "/api/auth/me", new { password = "a-brand-new-password", currentPassword = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Accept(browser, token, "fresh.person")).StatusCode);
        Assert.Equal("fresh.person", (await browser.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
    }

    [Fact]
    public async Task The_anonymous_invite_endpoints_are_limited_by_reservation_in_their_own_throttle_which_never_limits_password_sign_in()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var anon = app.Client();

        // A valid token gives its reservation back, so any number of lookups of a real link are fine.
        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress * 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await Lookup(anon, token)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(anon, InviteService.NewToken())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Accept(anon, InviteService.NewToken(), "guess.one")).StatusCode);
        for (var i = 2; i < InviteThrottle.MaxInvalidPerAddress; i++)
            Assert.Equal(HttpStatusCode.NotFound, (await JoinStart(anon, InviteService.NewToken(), "guess.one")).StatusCode);

        // Reserved before any work: even the real token is now refused, by all three endpoints.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Lookup(anon, token)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Accept(anon, token, "guess.one")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await JoinStart(anon, token, "guess.one")).StatusCode);

        // Signing in from the same address is untouched, and so is the fresh-sign-in proof.
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), AdminUsername, AdminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/users/invites", new { displayName = "Another", isAdmin = false, currentPassword = AdminPassword })).StatusCode);
    }

    [Fact]
    public async Task Failed_password_sign_ins_never_limit_the_invite_endpoints()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress; i++)
            await Login(app.Client(), "guess-" + i, "wrong-password");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(app.Client(), "guess-x", "wrong-password")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), token, "still.works")).StatusCode);
    }

    [Fact]
    public async Task The_token_and_its_hash_never_appear_in_the_logs()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, first) = await CreateInviteAsync(admin);
        var second = await RenewAsync(admin, id);
        var (_, joined) = await CreateInviteAsync(admin, "Joiner");

        await Lookup(app.Client(), second);
        await Accept(app.Client(), "not-a-real-token", "secret.chosen.name");
        await Accept(app.Client(), second, "taken.check");
        await app.JoinAsync(app.Client(), joined, "joiner.one", "joiner-subject");

        var logs = app.Logs.All;
        foreach (var token in new[] { first, second, joined })
        {
            var hash = InviteService.HashToken(token)!;
            Assert.DoesNotContain(token, logs);
            Assert.DoesNotContain(hash, logs, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("secret.chosen.name", logs);
        Assert.Contains("invite", logs, StringComparison.OrdinalIgnoreCase); // the capture did see the invite work
    }

    [Fact]
    public async Task The_user_list_shows_when_each_person_last_signed_in()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "never.in", "member-likes-limes-1");

        var users = (await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users"))!;

        Assert.NotNull(users.Single(u => u.Username == AdminUsername).LastSignedInAt);
        Assert.Null(users.Single(u => u.Username == "never.in").LastSignedInAt);
        Assert.Contains("\"lastSignedInAt\":null", await admin.GetStringAsync("/api/users"));
    }

    private static async Task<string> CreateInviteFromAsync(HttpClient admin, string password, string displayName)
    {
        var response = await admin.PostAsJsonAsync("/api/users/invites", new { displayName, isAdmin = false, currentPassword = password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!.Token;
    }
}
