using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SessionKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Races in sign-in (docs/SPEC.md 4.1d), each interleaved by hand at a chosen save: a settings save against the
/// single-sign-on callback's own save, two password writes against each other, and an invite against its creator's demotion.
/// </summary>
public class SignInRaceTests
{
    private const string MemberPassword = "member-password-1";
    private const string TwoPassword = "admin-two-password";

    private static async Task<(AuthApp App, HttpClient Admin)> AdminAppAsync(params (string, string)[] settings)
    {
        var app = AuthApp.Start(settings: settings);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"];

    private static Task<string?> StoredHashAsync(AuthApp app, Guid userId) =>
        app.Db(db => db.Set<User>().Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleAsync());

    /// <summary>Moves the stored settings version on by one, as another admin's save commits it; the snapshot is left alone.</summary>
    private static Task BumpSettingsVersionAsync(AuthApp app) => app.Db(async db =>
    {
        var row = await db.Set<Setting>().SingleOrDefaultAsync(s => s.Key == AuthSettingKeys.SettingsVersion);
        var next = (int.Parse(row?.Value ?? "0", CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        if (row is null) db.Add(new Setting { Key = AuthSettingKeys.SettingsVersion, Value = next });
        else row.Value = next;
        await db.SaveChangesAsync();
    });

    private static bool ChangesPasswordOf(DbContext db, Guid userId) =>
        db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == userId && e.State == EntityState.Modified && e.Property(u => u.PasswordHash).IsModified);

    // ---- The single-sign-on callback's own save is conditional on the settings version ----

    [Fact]
    public async Task A_settings_save_committing_just_before_a_sign_in_callback_saves_refuses_the_round_trip_and_starts_no_session()
    {
        var (app, _) = await AdminAppAsync(AuthApp.EnvOidc());
        await using var _ = app;
        var userId = await AddUserAsync(app, "linked.one", oidcSubject: "subject-1");
        var hook = new SaveHook(SaveHook.AddsASession, () => BumpSettingsVersionAsync(app));
        app.Host.Interceptors.Add(hook);
        var client = app.Client();

        var callback = await app.RoundTripAsync(client, "/api/auth/oidc/start", "subject-1");

        Assert.True(hook.Ran);
        Assert.Equal("/login?error=oidc_settings_changed", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Empty(await SessionIdsOfAsync(app, userId));
    }

    [Fact]
    public async Task A_settings_save_committing_just_before_a_link_callback_saves_refuses_the_link()
    {
        var (app, admin) = await AdminAppAsync(AuthApp.EnvOidc());
        await using var _ = app;
        await app.SetRowsAsync((AuthSettingKeys.SettingsVersion, "3"));
        var adminId = await UserIdAsync(app, AdminUsername);
        var hook = new SaveHook(db => db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == adminId && e.Property(u => u.OidcSubject).IsModified),
            () => BumpSettingsVersionAsync(app));
        app.Host.Interceptors.Add(hook);

        var callback = await app.LinkAsync(admin, AdminPassword, "subject-1", returnUrl: "/settings");

        Assert.True(hook.Ran);
        Assert.Contains("error=oidc_settings_changed", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Null(await app.Db(db => db.Set<User>().Where(u => u.Id == adminId).Select(u => u.OidcSubject).SingleAsync()));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_settings_save_committing_just_before_a_join_callback_saves_refuses_the_join_and_keeps_the_invite()
    {
        var (app, admin) = await AdminAppAsync(AuthApp.EnvOidc());
        await using var _ = app;
        var (_, token) = await InviteKit.CreateInviteAsync(admin);
        var hook = new SaveHook(SaveHook.AddsASession, () => BumpSettingsVersionAsync(app));
        app.Host.Interceptors.Add(hook);

        var callback = await app.JoinAsync(app.Client(), token, "joiner.one", "joiner-subject");

        Assert.True(hook.Ran);
        Assert.Equal("/join?error=oidc_settings_changed", callback.Headers.Location!.OriginalString);
        Assert.False(await app.Db(db => db.Set<User>().AnyAsync(u => u.Username == "joiner.one")));
        Assert.Equal(HttpStatusCode.OK, (await InviteKit.Lookup(app.Client(), token)).StatusCode);
    }

    // ---- A password write lands only on the hash it read ----

    [Fact]
    public async Task A_sign_in_that_re_hashes_an_old_hash_never_overwrites_a_password_reset_saved_meanwhile()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var oldHash = new PasswordHasher(new Argon2Parameters(MemoryKiB: 8192, Iterations: 1, Parallelism: 1)).Hash(MemberPassword);
        await app.Db(async db =>
        {
            (await db.Set<User>().SingleAsync(u => u.Id == memberId)).PasswordHash = oldHash;
            await db.SaveChangesAsync();
        });
        var hook = new SaveHook(db => ChangesPasswordOf(db, memberId),
            async () => Assert.Equal(HttpStatusCode.OK,
                (await admin.PatchAsJsonAsync($"/api/users/{memberId}", new { password = "member-password-2", currentPassword = AdminPassword })).StatusCode));
        app.Host.Interceptors.Add(hook);

        var signIn = await Login(app, "member.one", MemberPassword);

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        Assert.True(app.Service<PasswordHasher>().Verify("member-password-2", (await StoredHashAsync(app, memberId))!));
        Assert.Empty(await SessionIdsOfAsync(app, memberId));
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app, "member.one", "member-password-2")).StatusCode);
    }

    [Fact]
    public async Task A_sign_in_whose_hash_is_current_writes_no_password()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var before = await StoredHashAsync(app, memberId);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(app, "member.one", MemberPassword)).StatusCode);

        Assert.Equal(before, await StoredHashAsync(app, memberId));
    }

    [Fact]
    public async Task Of_two_own_password_changes_made_at_once_the_second_to_save_is_refused_and_the_first_keeps_its_session()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var first = await CookieAsync(app, "member.one", MemberPassword);
        var second = await CookieAsync(app, "member.one", MemberPassword);
        HttpResponseMessage? inner = null;
        // The first change has made every check and is about to save; the second runs whole in that instant.
        var hook = new SaveHook(db => ChangesPasswordOf(db, memberId),
            async () => inner = await Patch(app, second, "/api/auth/me", new { password = "from-the-second", currentPassword = MemberPassword }));
        app.Host.Interceptors.Add(hook);

        var outer = await Patch(app, first, "/api/auth/me", new { password = "from-the-first", currentPassword = MemberPassword });

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.OK, inner!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, outer.StatusCode);
        Assert.Equal("password_changed", await CodeOf(outer));
        Assert.True(app.Service<PasswordHasher>().Verify("from-the-second", (await StoredHashAsync(app, memberId))!));
        Assert.Equal(HttpStatusCode.OK, (await Get(app, CookieFrom(inner)!)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, first)).StatusCode);
    }

    [Fact]
    public async Task An_admin_reset_that_loses_to_the_persons_own_change_is_refused_and_their_change_stands()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var member = await CookieAsync(app, "member.one", MemberPassword);
        HttpResponseMessage? own = null;
        var hook = new SaveHook(db => ChangesPasswordOf(db, memberId),
            async () => own = await Patch(app, member, "/api/auth/me", new { password = "the-persons-own", currentPassword = MemberPassword }));
        app.Host.Interceptors.Add(hook);

        var reset = await admin.PatchAsJsonAsync($"/api/users/{memberId}", new { password = "the-admins-reset", currentPassword = AdminPassword });

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.OK, own!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, reset.StatusCode);
        Assert.Equal("password_changed", await CodeOf(reset));
        Assert.True(app.Service<PasswordHasher>().Verify("the-persons-own", (await StoredHashAsync(app, memberId))!));
    }

    [Fact]
    public async Task Sign_out_everywhere_racing_a_password_change_still_ends_every_session()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var here = await CookieAsync(app, "member.one", MemberPassword);
        var other = await CookieAsync(app, "member.one", MemberPassword);
        var hook = new SaveHook(db => db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == memberId && e.State == EntityState.Modified),
            async () => Assert.Equal(HttpStatusCode.OK,
                (await admin.PatchAsJsonAsync($"/api/users/{memberId}", new { password = "member-password-2", currentPassword = AdminPassword })).StatusCode));
        app.Host.Interceptors.Add(hook);

        var response = await Post(app, here, "/api/auth/logout/everywhere");

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, other)).StatusCode);
        Assert.Empty(await SessionIdsOfAsync(app, memberId));
    }

    // ---- An invite is only as good as its creator's current term as an administrator ----

    [Fact]
    public async Task An_invite_made_while_its_creator_is_being_demoted_stays_dead_after_they_are_made_an_admin_again()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var twoId = await CreateUserAsync(admin, "admin.two", TwoPassword, isAdmin: true);
        var two = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await AuthTestKit.Login(two, "admin.two", TwoPassword)).StatusCode);
        string? missed = null;
        // The demotion has loaded admin.two's invites; admin.two makes one more before the demotion saves.
        var hook = new SaveHook(db => db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == twoId && e.Property(u => u.IsAdmin).IsModified),
            async () => missed = await CreateInviteFromAsync(two, "Made meanwhile"));
        app.Host.Interceptors.Add(hook);

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isAdmin = false })).StatusCode);
        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isAdmin = true, currentPassword = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await InviteKit.Lookup(app.Client(), missed)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await InviteKit.Accept(app.Client(), missed, "too.late")).StatusCode);
        var made = await CreateInviteFromAsync(two, "Made after");
        Assert.Equal(HttpStatusCode.NoContent, (await InviteKit.Accept(app.Client(), made, "in.time")).StatusCode);
    }

    [Fact]
    public async Task An_invite_made_before_its_creator_was_disabled_stays_dead_after_they_are_re_enabled()
    {
        var (app, admin) = await AdminAppAsync();
        await using var _ = app;
        var twoId = await CreateUserAsync(admin, "admin.two", TwoPassword, isAdmin: true);
        var two = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await AuthTestKit.Login(two, "admin.two", TwoPassword)).StatusCode);
        string? missed = null;
        var hook = new SaveHook(db => db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == twoId && e.Property(u => u.IsDisabled).IsModified),
            async () => missed = await CreateInviteFromAsync(two, "Made meanwhile"));
        app.Host.Interceptors.Add(hook);

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isDisabled = true })).StatusCode);
        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isDisabled = false, currentPassword = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await InviteKit.Accept(app.Client(), missed, "too.late")).StatusCode);
    }

    private static async Task<string> CreateInviteFromAsync(HttpClient two, string displayName)
    {
        var response = await two.PostAsJsonAsync("/api/users/invites", new { displayName, isAdmin = false, currentPassword = TwoPassword });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!.Token;
    }
}
