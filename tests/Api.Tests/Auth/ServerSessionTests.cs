using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SessionKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Server-side sessions (docs/SPEC.md 4.1d): a session works only while its row exists, its stamp matches and its user is enabled.</summary>
public class ServerSessionTests
{
    private const string MemberPassword = "member-likes-limes-1";

    private static async Task<(AuthApp App, HttpClient Admin)> AdminAppAsync(TimeProvider? clock = null, params (string, string)[] settings)
    {
        var app = AuthApp.Start(clock: clock, settings: settings);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin);
    }

    [Fact]
    public async Task A_copied_cookie_stops_working_once_its_password_session_signs_out()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        var copy = cookie;

        Assert.Equal(HttpStatusCode.NoContent, (await Post(app, cookie, "/api/auth/logout")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, copy)).StatusCode);
    }

    [Fact]
    public async Task A_copied_cookie_stops_working_once_its_single_sign_on_session_signs_out()
    {
        var (app, _) = await AdminAppAsync(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));
        await using var __ = app;
        var browser = app.Client();
        var callback = await app.RoundTripAsync(browser, "/api/auth/oidc/start", "sso-subject");
        var copy = CookieFrom(callback)!;
        Assert.Equal(HttpStatusCode.OK, (await Get(app, copy)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/auth/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, copy)).StatusCode);
    }

    [Fact]
    public async Task Signing_out_one_session_leaves_the_persons_other_sessions_signed_in()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        await CreateUserAsync(admin, "member.one", MemberPassword);
        var phone = await CookieAsync(app, "member.one", MemberPassword);
        var laptop = await CookieAsync(app, "member.one", MemberPassword);

        await Post(app, phone, "/api/auth/logout");

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, phone)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(app, laptop)).StatusCode);
    }

    [Fact]
    public async Task A_cookie_naming_no_stored_session_is_refused()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        var id = SessionIdOf(app, cookie)!.Value;

        await app.Db(async db =>
        {
            db.Remove(await db.Set<Session>().SingleAsync(s => s.Id == id));
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, cookie)).StatusCode);
    }

    [Fact]
    public async Task A_cookie_carrying_no_session_id_or_one_that_is_not_a_guid_is_refused()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var user = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == memberId));

        var noId = Forge(app, AuthPrincipal.Create(user));
        var identity = (ClaimsIdentity)AuthPrincipal.Create(user).Identity!;
        identity.AddClaim(new Claim(AuthPrincipal.SessionIdClaim, "not-a-guid"));
        var notAGuid = Forge(app, new ClaimsPrincipal(identity));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, noId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, notAGuid)).StatusCode);
    }

    [Fact]
    public async Task A_browser_holding_a_cookie_from_before_server_sessions_is_signed_out_once_then_signs_in_by_password_and_stays_in()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var user = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == memberId));
        var browser = app.Client();

        var old = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        old.Headers.Add("Cookie", Forge(app, AuthPrincipal.Create(user)));
        var refused = await browser.SendAsync(old);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.True(ClearsCookie(refused));

        Assert.Equal(HttpStatusCode.NoContent, (await Login(browser, "member.one", MemberPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_browser_holding_a_cookie_from_before_server_sessions_is_signed_out_once_then_signs_in_by_single_sign_on_and_stays_in()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var memberId = await AddUserAsync(app, "sso.person", "sso-subject");
        var user = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == memberId));
        var browser = app.Client();

        var old = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        old.Headers.Add("Cookie", Forge(app, AuthPrincipal.Create(user)));
        var refused = await browser.SendAsync(old);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.True(ClearsCookie(refused));

        await app.RoundTripAsync(browser, "/api/auth/oidc/start", "sso-subject");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_session_ends_90_days_after_it_started_however_much_it_is_used()
    {
        var clock = InviteKit.WholeSecondClock();
        var (app, admin) = await AdminAppAsync(clock);
        await using var _ = app;
        await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        var started = clock.Now;

        foreach (var days in new[] { 20, 40, 60, 80 })
        {
            clock.Now = started.AddDays(days);
            var used = await Get(app, cookie);
            Assert.Equal(HttpStatusCode.OK, used.StatusCode);
            cookie = CookieFrom(used) ?? cookie;
        }
        clock.Now = started + SessionRules.MaxAge - TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.OK, (await Get(app, cookie)).StatusCode);

        clock.Now = started + SessionRules.MaxAge;
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, cookie)).StatusCode);
    }

    [Fact]
    public async Task A_renewed_sliding_cookie_still_works_and_still_dies_on_sign_out()
    {
        var clock = InviteKit.WholeSecondClock();
        var (app, admin) = await AdminAppAsync(clock);
        await using var _ = app;
        await CreateUserAsync(admin, "member.one", MemberPassword);
        var first = await CookieAsync(app, "member.one", MemberPassword);

        clock.Now += TimeSpan.FromDays(16);
        var used = await Get(app, first);
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        var renewed = CookieFrom(used);
        Assert.NotNull(renewed);
        Assert.Equal(SessionIdOf(app, first), SessionIdOf(app, renewed!));
        Assert.Equal(HttpStatusCode.OK, (await Get(app, renewed!)).StatusCode);

        await Post(app, renewed!, "/api/auth/logout");

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, renewed!)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, first)).StatusCode);
    }

    private static async Task AssertOneNewSessionAsync(AuthApp app, Guid userId, int before)
    {
        var sessions = await SessionsOfAsync(app, userId);
        Assert.Equal(before + 1, sessions.Count);
        var lastSignedIn = await app.Db(db => db.Set<User>().Where(u => u.Id == userId).Select(u => u.LastSignedInAt).SingleAsync());
        Assert.NotNull(lastSignedIn);
        Assert.Equal(sessions.Max(s => s.CreatedAt), lastSignedIn);
    }

    [Fact]
    public async Task Set_up_and_a_password_sign_in_each_store_exactly_one_session_and_set_last_signed_in()
    {
        var (app, _) = await AdminAppAsync();
        await using var __ = app;
        var adminId = await UserIdAsync(app, AdminUsername);
        await AssertOneNewSessionAsync(app, adminId, before: 0);

        await CookieAsync(app, AdminUsername, AdminPassword);

        await AssertOneNewSessionAsync(app, adminId, before: 1);
    }

    [Fact]
    public async Task Single_sign_on_as_an_existing_user_and_by_automatic_creation_each_store_exactly_one_session()
    {
        var (app, _) = await AdminAppAsync(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));
        await using var __ = app;
        var existing = await AddUserAsync(app, "existing.person", "existing-subject");

        await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "existing-subject");
        await AssertOneNewSessionAsync(app, existing, before: 0);

        await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "new-subject", preferredUsername: "made.here");
        await AssertOneNewSessionAsync(app, await UserIdAsync(app, "made.here"), before: 0);
    }

    [Fact]
    public async Task Single_sign_on_as_the_first_administrator_stores_exactly_one_session()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));

        await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "first-subject", preferredUsername: "first.person");

        await AssertOneNewSessionAsync(app, await UserIdAsync(app, "first.person"), before: 0);
    }

    [Fact]
    public async Task Accepting_an_invite_by_password_and_by_join_each_store_exactly_one_session()
    {
        var (app, admin) = await AdminAppAsync(settings: AuthApp.EnvOidc());
        await using var _ = app;
        var (_, byPassword) = await InviteKit.CreateInviteAsync(admin, "By Password");
        var (_, byJoin) = await InviteKit.CreateInviteAsync(admin, "By Join");

        Assert.Equal(HttpStatusCode.NoContent, (await InviteKit.Accept(app.Client(), byPassword, "by.password")).StatusCode);
        await AssertOneNewSessionAsync(app, await UserIdAsync(app, "by.password"), before: 0);

        await app.JoinAsync(app.Client(), byJoin, "by.join", "join-subject");
        await AssertOneNewSessionAsync(app, await UserIdAsync(app, "by.join"), before: 0);
    }

    public static TheoryData<string> ReissuingChanges => new() { "own password", "admin's own password", "unlink", "link" };

    [Theory]
    [MemberData(nameof(ReissuingChanges))]
    public async Task A_change_that_reissues_the_session_keeps_its_id_stores_no_session_and_removes_the_persons_other_rows(string change)
    {
        var (app, admin) = await AdminAppAsync(settings: AuthApp.EnvOidc());
        await using var _ = app;
        var adminId = await UserIdAsync(app, AdminUsername);
        if (change == "unlink") await app.LinkAsync(admin, AdminPassword, "admin-subject");
        var thisSession = Assert.Single(await SessionIdsOfAsync(app, adminId));
        var otherDevice = await CookieAsync(app, AdminUsername, AdminPassword);
        var lastSignedIn = await app.Db(db => db.Set<User>().Where(u => u.Id == adminId).Select(u => u.LastSignedInAt).SingleAsync());

        var response = change switch
        {
            "own password" => await admin.PatchAsJsonAsync("/api/auth/me", new { password = "a-new-admin-likes-limes", currentPassword = AdminPassword }),
            "admin's own password" => await admin.PatchAsJsonAsync($"/api/users/{adminId}", new { password = "a-new-admin-likes-limes", currentPassword = AdminPassword }),
            "unlink" => await admin.PostAsJsonAsync("/api/auth/oidc/unlink", new { currentPassword = AdminPassword }),
            _ => await app.LinkAsync(admin, AdminPassword, "admin-subject"),
        };

        Assert.True(response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Redirect, $"{response.StatusCode}");
        Assert.Equal(thisSession, SessionIdOf(app, CookieFrom(response)!));
        Assert.Equal(new[] { thisSession }, await SessionIdsOfAsync(app, adminId));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, otherDevice)).StatusCode);
        Assert.Equal(lastSignedIn, await app.Db(db => db.Set<User>().Where(u => u.Id == adminId).Select(u => u.LastSignedInAt).SingleAsync()));
    }

    [Fact]
    public async Task A_re_authentication_keeps_the_session_id_and_stores_no_session()
    {
        var clock = new ManualClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var admin = app.Client();
        await app.RoundTripAsync(admin, "/api/auth/oidc/start", "admin-subject", preferredUsername: "sso.admin");
        var adminId = await UserIdAsync(app, "sso.admin");
        var thisSession = Assert.Single(await SessionIdsOfAsync(app, adminId));

        var reauth = await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start?returnUrl=/settings", "admin-subject", authTime: clock.Now);

        Assert.Equal("/settings", reauth.Headers.Location!.OriginalString);
        Assert.Equal(thisSession, SessionIdOf(app, CookieFrom(reauth)!));
        Assert.Equal(new[] { thisSession }, await SessionIdsOfAsync(app, adminId));
    }

    [Fact]
    public async Task A_sign_in_that_starts_just_after_a_password_change_saves_keeps_its_session()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var adminId = await UserIdAsync(app, AdminUsername);
        string? concurrent = null;
        var hook = new SaveHook(SaveHook.ChangesAUser, async () => concurrent = await CookieAsync(app, AdminUsername, "a-new-admin-likes-limes"), afterSave: true);
        app.Host.Interceptors.Add(hook);
        // The hook is armed only now: the next save that changes a user is the password change's own.
        var response = await admin.PatchAsJsonAsync("/api/auth/me", new { password = "a-new-admin-likes-limes", currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(hook.Ran);
        Assert.Contains(SessionIdOf(app, concurrent!)!.Value, await SessionIdsOfAsync(app, adminId));
        Assert.Equal(HttpStatusCode.OK, (await Get(app, concurrent!)).StatusCode);
    }

    [Fact]
    public async Task Sign_out_everywhere_ends_every_session_of_that_person_this_one_included_and_removes_their_rows()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var adminId = await UserIdAsync(app, AdminUsername);
        var otherDevice = await CookieAsync(app, AdminUsername, AdminPassword);

        var response = await admin.PostAsync("/api/auth/logout/everywhere", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, otherDevice)).StatusCode);
        Assert.Empty(await SessionIdsOfAsync(app, adminId));
        Assert.Contains(app.Logs.Lines, l => l.Contains("Signed out everywhere", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sign_out_everywhere_needs_a_signed_in_person()
    {
        await using var app = AuthApp.Start();
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().PostAsync("/api/auth/logout/everywhere", null)).StatusCode);
    }

    [Fact]
    public async Task A_sign_out_of_the_same_session_just_before_sign_out_everywhere_saves_still_leaves_the_other_session_ended()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var adminId = await UserIdAsync(app, AdminUsername);
        var here = await CookieAsync(app, AdminUsername, AdminPassword);
        var otherDevice = await CookieAsync(app, AdminUsername, AdminPassword);
        var hook = new SaveHook(SaveHook.ChangesAUser, async () => Assert.Equal(HttpStatusCode.NoContent, (await Post(app, here, "/api/auth/logout")).StatusCode));
        app.Host.Interceptors.Add(hook);

        var response = await Post(app, here, "/api/auth/logout/everywhere");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, otherDevice)).StatusCode);
        Assert.Empty(await SessionIdsOfAsync(app, adminId));
    }

    [Fact]
    public async Task A_sign_in_overlapping_a_password_reset_does_not_survive_it()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var hook = new SaveHook(
            db => db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == memberId && e.Property(u => u.LastSignedInAt).IsModified),
            async () => Assert.Equal(HttpStatusCode.OK,
                (await admin.PatchAsJsonAsync($"/api/users/{memberId}", new { password = "member-likes-limes-2", currentPassword = AdminPassword })).StatusCode));
        app.Host.Interceptors.Add(hook);

        var signIn = await Login(app, "member.one", MemberPassword);

        // The sign-in's save lands only on the password it checked, so it is refused and starts no session.
        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        Assert.True(hook.Ran);
        Assert.Null(CookieFrom(signIn));
        Assert.Empty(await SessionIdsOfAsync(app, memberId));
    }

    [Fact]
    public async Task Pruning_removes_the_signed_in_persons_rows_beyond_20_and_expired_rows_of_every_person()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var gone = await AddUserAsync(app, "never.back");
        var now = DateTimeOffset.UtcNow;
        var old = await AddSessionsAsync(app, memberId, Enumerable.Range(1, 25).Select(h => now.AddHours(-h)));
        var stale = await AddSessionsAsync(app, gone, [now - SessionRules.MaxAge - TimeSpan.FromDays(1), now.AddDays(-10)]);

        var cookie = await CookieAsync(app, "member.one", MemberPassword);

        var kept = await SessionIdsOfAsync(app, memberId);
        Assert.Equal(SessionRules.MaxPerUser, kept.Count);
        Assert.Contains(SessionIdOf(app, cookie)!.Value, kept);
        Assert.Equal(old.Take(19).Order(), kept.Where(id => id != SessionIdOf(app, cookie)).Order());
        Assert.Equal(new[] { stale[1] }, await SessionIdsOfAsync(app, gone));
    }

    [Fact]
    public async Task Pruning_never_removes_the_session_in_the_signed_in_principal_even_with_20_newer_rows()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        var signedIn = SessionIdOf(app, cookie)!.Value;
        var now = DateTimeOffset.UtcNow;
        var newer = await AddSessionsAsync(app, memberId, Enumerable.Range(1, 20).Select(m => now.AddMinutes(m)));

        await app.Service<SessionStore>().PruneAsync(memberId, signedIn);

        var kept = await SessionIdsOfAsync(app, memberId);
        Assert.Contains(signedIn, kept);
        Assert.Equal(SessionRules.MaxPerUser, kept.Count);
        Assert.DoesNotContain(newer[0], kept); // the oldest of the newer rows is the one counted out
        Assert.Equal(HttpStatusCode.OK, (await Get(app, cookie)).StatusCode);
    }

    [Fact]
    public async Task A_prune_that_finds_a_row_already_gone_still_removes_the_rest_and_the_sign_in_succeeds()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var now = DateTimeOffset.UtcNow;
        var old = await AddSessionsAsync(app, memberId, Enumerable.Range(1, 22).Select(h => now.AddHours(-h)));
        var oldest = old[^1];
        var hook = new SaveHook(SaveHook.DeletesSessions, () => app.Db(async db =>
        {
            db.Remove(await db.Set<Session>().SingleAsync(s => s.Id == oldest)); // a sign-out got there first
            await db.SaveChangesAsync();
        }));
        app.Host.Interceptors.Add(hook);

        var signIn = await Login(app, "member.one", MemberPassword);

        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        Assert.True(hook.Ran);
        var kept = await SessionIdsOfAsync(app, memberId);
        Assert.Equal(SessionRules.MaxPerUser, kept.Count);
        Assert.DoesNotContain(old[^2], kept);
        Assert.DoesNotContain(old[^3], kept);
    }

    [Fact]
    public async Task A_prune_whose_conflicts_outlast_the_retries_logs_the_failure_and_the_sign_in_succeeds()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var now = DateTimeOffset.UtcNow;
        await AddSessionsAsync(app, memberId, Enumerable.Range(1, 22).Select(h => now.AddHours(-h)));
        var conflicts = new EndlessSessionConflict();
        app.Host.Interceptors.Add(conflicts);

        var signIn = await Login(app, "member.one", MemberPassword);

        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        Assert.Equal(6, conflicts.Attempts);
        Assert.Contains(app.Logs.Lines, l => l.Contains("Session rows not removed", StringComparison.Ordinal) && l.Contains("DbUpdateConcurrencyException", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await Get(app, CookieFrom(signIn)!)).StatusCode);
    }

    [Fact]
    public async Task A_ticket_naming_another_persons_session_row_is_refused_and_the_owners_cookie_still_works()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var owner = await CookieAsync(app, AdminUsername, AdminPassword);
        var member = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == memberId));

        // The other person's id with the owner's session and even the owner's stamp: the row must belong to the ticket's user.
        var ownerStamp = PrincipalOf(app, owner).FindFirstValue(AuthPrincipal.SessionStampClaim)!;
        var identity = (ClaimsIdentity)AuthPrincipal.Create(member, SessionIdOf(app, owner)).Identity!;
        identity.RemoveClaim(identity.FindFirst(AuthPrincipal.SessionStampClaim));
        identity.AddClaim(new Claim(AuthPrincipal.SessionStampClaim, ownerStamp));
        var borrowed = Forge(app, new ClaimsPrincipal(identity));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, borrowed)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(app, owner)).StatusCode);
    }

    [Fact]
    public async Task Removing_sessions_when_many_of_the_rows_are_already_gone_still_removes_the_rest()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var real = await AddSessionsAsync(app, memberId, [DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(-2)]);
        var gone = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToList();

        var removed = await app.Service<SessionStore>().RemoveAsync([.. gone, .. real]);

        Assert.Equal(2, removed);
        Assert.Empty(await SessionIdsOfAsync(app, memberId));
    }

    /// <summary>A request the browser abandoned (a tab closed) still ends the session: sign-out writes never take the request's token.</summary>

    [Theory]
    [InlineData("/api/auth/logout")]
    [InlineData("/api/auth/logout/everywhere")]
    public async Task A_sign_out_whose_request_was_abandoned_still_removes_the_session(string path)
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        await CreateUserAsync(admin, "member.one", MemberPassword);
        var memberId = await UserIdAsync(app, "member.one");
        var cookie = await CookieAsync(app, "member.one", MemberPassword);

        // The test server may report the abandoned request as cancelled; what matters is what was written.
        try
        {
            await app.Factory.Server.SendAsync(c =>
            {
            c.Request.Method = "POST";
            c.Request.Scheme = "https";
            c.Request.Path = path;
            c.Request.Headers["Cookie"] = cookie;
            c.Request.Headers["X-Requested-With"] = "fetch";
            c.RequestAborted = new CancellationToken(canceled: true);
            });
        }
        catch (OperationCanceledException)
        {
        }

        Assert.DoesNotContain(SessionIdOf(app, cookie)!.Value, await SessionIdsOfAsync(app, memberId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, cookie)).StatusCode);
    }
}