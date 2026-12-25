using System.Net;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SecondFactorKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Races in two-step sign-in (docs/SPEC.md 4.45), each interleaved by hand just before a chosen save.</summary>
public class SecondFactorRaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_code_in_two_sign_ins_at_once_passes_once(bool backupCode)
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var code = backupCode ? phone.BackupCodes[0] : phone.Next();
        HttpResponseMessage? second = null;
        app.Host.Interceptors.Add(new SaveHook(backupCode ? RemovesABackupCode : MovesAStep, async () => second = await LoginAsync(app, code)));

        var first = await LoginAsync(app, code);

        Assert.Equal(HttpStatusCode.NoContent, second!.StatusCode);
        await AssertRefusedAsync(first, HttpStatusCode.Unauthorized, "second_factor_wrong");
        Assert.Equal(2, await app.Db(db => db.Set<Session>().CountAsync())); // the administrator's own and the one that passed
    }

    [Fact]
    public async Task One_code_in_a_sign_in_and_a_fresh_sign_in_at_once_passes_once()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var code = phone.Next();
        HttpResponseMessage? other = null;
        app.Host.Interceptors.Add(new SaveHook(MovesAStep, async () => other = await LoginAsync(app, code)));

        var change = await SendAsync(admin, HttpMethod.Post, "/api/users/invites", new { displayName = "Someone", isAdmin = false }, code);

        Assert.Equal(HttpStatusCode.NoContent, other!.StatusCode);
        await AssertRefusedAsync(change, HttpStatusCode.Forbidden, "second_factor_wrong", freshSignIn: "code");
        Assert.Equal(0, await app.Db(db => db.Set<Invite>().CountAsync()));
    }

    [Fact]
    public async Task A_sign_in_past_the_password_when_it_is_turned_on_gets_a_cookie_refused_on_its_first_request()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        app.Host.Interceptors.Add(new SaveHook(SaveHook.AddsASession, () => TurnOnAsync(admin, clock)));

        var response = await LoginAsync(app); // no code: it was off when the password was checked

        Assert.True(await IsOnAsync(app, await SessionKit.UserIdAsync(app, AdminUsername)));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SessionKit.Get(app, SessionKit.CookieFrom(response)!)).StatusCode);
    }

    private static bool TurnsOn(DbContext db) =>
        db.ChangeTracker.Entries<SecondFactor>().Any(e => e.State == EntityState.Modified && e.Property(f => f.OnSince).IsModified);

    [Fact]
    public async Task A_code_judged_against_one_secret_never_turns_on_another_that_a_second_Start_put_in_its_place()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var started = await JsonAsync(await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword }));
        var secret = FromBase32((string)started["secret"]!);
        app.Host.Interceptors.Add(new SaveHook(TurnsOn, () => SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword })));

        var response = await SendAsync(admin, HttpMethod.Post, Base + "/confirm", new { code = Totp.CodeAt(secret, Totp.StepAt(clock.Now)) });

        await AssertRefusedAsync(response, HttpStatusCode.Conflict, "second_factor_start_again");
        Assert.Equal(("off", 0), await StateAsync(admin));
        Assert.Equal(0, await app.Db(db => db.Set<BackupCode>().CountAsync()));
    }

    [Fact]
    public async Task Two_confirms_at_once_turn_it_on_once_with_one_set_of_backup_codes()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var cookie = await SessionKit.CookieAsync(app, AdminUsername, AdminPassword);
        var started = await JsonAsync(await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword }));
        var body = new { code = Totp.CodeAt(FromBase32((string)started["secret"]!), Totp.StepAt(clock.Now)) };
        HttpResponseMessage? second = null;
        app.Host.Interceptors.Add(new SaveHook(TurnsOn, async () => second = await SessionKit.Post(app, cookie, Base + "/confirm", body)));

        var first = await SendAsync(admin, HttpMethod.Post, Base + "/confirm", body);

        Assert.Equal(HttpStatusCode.OK, second!.StatusCode);
        await AssertRefusedAsync(first, HttpStatusCode.Conflict, "second_factor_on");
        var codes = await CodesAsync(second);
        Assert.Equal(10, await app.Db(db => db.Set<BackupCode>().CountAsync()));
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, codes[0])).StatusCode);
    }

    [Fact]
    public async Task A_Start_that_lands_after_it_was_turned_on_takes_nothing_away()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var started = await JsonAsync(await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword }));
        var phone = new Phone(clock, FromBase32((string)started["secret"]!), []);
        app.Host.Interceptors.Add(new SaveHook(MovesAStep, () => SendAsync(admin, HttpMethod.Post, Base + "/confirm", new { code = phone.Now })));

        var response = await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Next())).StatusCode);
    }

    private static bool TurnsOff(DbContext db) => db.ChangeTracker.Entries<SecondFactor>().Any(e => e.State == EntityState.Deleted);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Off_stands_though_a_code_is_spent_just_before_it_saves(bool backupCode)
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var code = phone.Next();
        var spent = backupCode ? phone.BackupCodes[0] : null;
        app.Host.Interceptors.Add(new SaveHook(TurnsOff, () => LoginAsync(app, spent ?? phone.Next())));

        var response = await SendAsync(admin, HttpMethod.Post, Base + "/off", new { currentPassword = AdminPassword }, code);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((0, 0), await app.Db(async db => (await db.Set<SecondFactor>().CountAsync(), await db.Set<BackupCode>().CountAsync())));
        Assert.Equal(("off", 0), await StateAsync(admin));
    }

    [Fact]
    public async Task An_administrators_off_stands_though_a_code_is_spent_just_before_it_saves()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var id = await CreateUserAsync(admin, MemberName, MemberPassword);
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        var phone = await TurnOnAsync(member, clock, MemberPassword);
        HttpResponseMessage? between = null;
        app.Host.Interceptors.Add(new SaveHook(TurnsOff, async () => between = await LoginAsync(app, phone.Next(), MemberName, MemberPassword)));

        Assert.Equal(HttpStatusCode.OK, (await PostJson(admin, $"/api/users/{id}/second-factor/off", new { currentPassword = AdminPassword })).StatusCode);

        Assert.False(await IsOnAsync(app, id));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SessionKit.Get(app, SessionKit.CookieFrom(between!)!)).StatusCode); // ended with the rest
    }

    /// <summary>Its row is added after the off took the others away, so only the new session stamp refuses it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_in_past_the_code_when_it_is_turned_off_gets_a_cookie_refused_on_its_first_request(bool byAdministrator)
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var id = await CreateUserAsync(admin, MemberName, MemberPassword);
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        var phone = await TurnOnAsync(member, clock, MemberPassword);
        var code = phone.Next();
        HttpResponseMessage? off = null;
        app.Host.Interceptors.Add(new SaveHook(SaveHook.AddsASession, async () => off = byAdministrator
            ? await PostJson(admin, $"/api/users/{id}/second-factor/off", new { currentPassword = AdminPassword })
            : await SendAsync(member, HttpMethod.Post, Base + "/off", new { currentPassword = MemberPassword }, phone.BackupCodes[0])));

        var response = await LoginAsync(app, code, MemberName, MemberPassword);

        Assert.True(off!.IsSuccessStatusCode);
        Assert.False(await IsOnAsync(app, id));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SessionKit.Get(app, SessionKit.CookieFrom(response)!)).StatusCode);
    }

    /// <summary>Demoted after the cookie was judged and before the roster was read, so only reading them again refuses it.</summary>
    [Fact]
    public async Task An_administrator_demoted_before_the_roster_is_read_turns_nothing_off()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var id = await CreateUserAsync(admin, MemberName, MemberPassword);
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        await TurnOnAsync(member, clock, MemberPassword);
        await CreateUserAsync(admin, "admin.two", "admin-two-likes-limes", isAdmin: true);
        var two = await SessionKit.CookieAsync(app, "admin.two", "admin-two-likes-limes");
        var adminId = await SessionKit.UserIdAsync(app, AdminUsername);
        app.Host.Interceptors.Add(new AroundRosterRead(before: true, () => SessionKit.Patch(app, two, $"/api/users/{adminId}", new { isAdmin = false })));

        var response = await PostJson(admin, $"/api/users/{id}/second-factor/off", new { currentPassword = AdminPassword });

        Assert.False(response.IsSuccessStatusCode);
        Assert.False(await app.Db(db => db.Set<User>().Where(u => u.Id == adminId).Select(u => u.IsAdmin).SingleAsync()));
        Assert.True(await IsOnAsync(app, id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_administrator_demoted_meanwhile_turns_nothing_off(bool justBeforeTheSave)
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var id = await CreateUserAsync(admin, MemberName, MemberPassword);
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        await TurnOnAsync(member, clock, MemberPassword);
        await CreateUserAsync(admin, "admin.two", "admin-two-likes-limes", isAdmin: true);
        var two = await SessionKit.CookieAsync(app, "admin.two", "admin-two-likes-limes");
        var adminId = await SessionKit.UserIdAsync(app, AdminUsername);
        Task Demote() => SessionKit.Patch(app, two, $"/api/users/{adminId}", new { isAdmin = false });
        app.Host.Interceptors.Add(justBeforeTheSave ? new SaveHook(TurnsOff, Demote) : new BeforeCommandNaming(id, Demote));

        var response = await PostJson(admin, $"/api/users/{id}/second-factor/off", new { currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("The administrators changed", await response.Content.ReadAsStringAsync());
        Assert.True(await IsOnAsync(app, id));
        Assert.Equal(10, await CodesLeftAsync(app, id));
    }

    [Fact]
    public async Task A_password_changed_meanwhile_stops_it_being_turned_on()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var cookie = await SessionKit.CookieAsync(app, AdminUsername, AdminPassword);
        var started = await JsonAsync(await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword }));
        app.Host.Interceptors.Add(new SaveHook(TurnsOn, () =>
            SessionKit.Patch(app, cookie, "/api/auth/me", new { password = "another-likes-limes-2", currentPassword = AdminPassword })));

        var response = await SendAsync(admin, HttpMethod.Post, Base + "/confirm", new { code = Totp.CodeAt(FromBase32((string)started["secret"]!), Totp.StepAt(clock.Now)) });

        await AssertRefusedAsync(response, HttpStatusCode.Conflict, User.PasswordChangedCode);
        Assert.False(await IsOnAsync(app, await SessionKit.UserIdAsync(app, AdminUsername)));
    }
}
