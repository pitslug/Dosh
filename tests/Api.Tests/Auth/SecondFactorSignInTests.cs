using System.Data.Common;
using System.Net;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SecondFactorKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Signing in with a password and a code (docs/SPEC.md 4.45): every answer, what it leaves behind, and the limits.</summary>
public class SecondFactorSignInTests
{
    private const string Needed = "Enter the code from your authenticator app. If this app has no box for it, update the app.";
    private const string WrongWords = "That code is not right. Codes change every 30 seconds and work once.";
    private const string TriesWords = "Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.";
    private const string UnreadableWords =
        "Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.";

    private static Task<int> SessionsAsync(AuthApp app) => app.Db(db => db.Set<Session>().CountAsync());

    private static async Task AssertNoSessionAsync(AuthApp app, HttpResponseMessage response, HttpStatusCode status, string code, string words)
    {
        await AssertRefusedAsync(response, status, code, words);
        Assert.Equal(1, await SessionsAsync(app)); // the administrator's own, from setting up
    }

    [Fact]
    public async Task A_right_password_alone_is_asked_for_the_code_and_opens_nothing()
    {
        var (app, _, _, _) = await StartWithItOnAsync();
        await using var _app = app;
        await AssertNoSessionAsync(app, await LoginAsync(app), HttpStatusCode.Unauthorized, "second_factor_needed", Needed);
        await AssertNoSessionAsync(app, await LoginAsync(app, "  "), HttpStatusCode.Unauthorized, "second_factor_needed", Needed);
    }

    [Fact]
    public async Task Being_asked_for_the_code_uses_up_none_of_the_tries_for_the_password()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 0; i < 4; i++) await LoginAsync(app, password: "wrong-password");
        await LoginAsync(app); // the password was right: the count for this name starts again
        for (var i = 0; i < 4; i++) await LoginAsync(app, password: "wrong-password");
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Next())).StatusCode);
    }

    [Fact]
    public async Task The_password_and_the_code_together_sign_in_and_the_session_works()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var response = await LoginAsync(app, phone.Next());
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SessionKit.Get(app, SessionKit.CookieFrom(response)!)).StatusCode);
    }

    [Theory]
    [InlineData("letters")]
    [InlineData("12345")]
    [InlineData("0a1b-2c3d-4e5f-6g7h")]
    public async Task A_wrong_code_is_refused_and_opens_nothing(string code)
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await AssertNoSessionAsync(app, await LoginAsync(app, code), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
        await AssertNoSessionAsync(app, await LoginAsync(app, phone.Wrong()), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
    }

    [Fact]
    public async Task A_code_used_to_turn_it_on_or_to_sign_in_never_works_again()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await AssertNoSessionAsync(app, await LoginAsync(app, phone.Now), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
        var code = phone.Next();
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, code)).StatusCode);
        await AssertRefusedAsync(await LoginAsync(app, code), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
    }

    [Fact]
    public async Task A_backup_code_signs_in_once_however_it_is_typed()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var code = phone.BackupCodes[3];
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, code.ToUpperInvariant().Replace('-', ' '))).StatusCode);
        await AssertRefusedAsync(await LoginAsync(app, code), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
        Assert.Equal(("on", 9), await StateAsync(admin));
    }

    [Fact]
    public async Task Someone_elses_code_and_backup_code_are_wrong()
    {
        var (app, admin, phone, clock) = await StartWithItOnAsync();
        await using var _app = app;
        await SendAsync(admin, HttpMethod.Post, "/api/users", new { username = MemberName, displayName = "Member", password = MemberPassword }, phone.Next());
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        var theirs = await TurnOnAsync(member, clock, MemberPassword);

        await AssertRefusedAsync(await LoginAsync(app, theirs.BackupCodes[0]), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
        await AssertRefusedAsync(await LoginAsync(app, theirs.Next()), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
        Assert.Equal(10, await CodesLeftAsync(app, await SessionKit.UserIdAsync(app, MemberName)));
    }

    [Fact]
    public async Task Five_wrong_codes_are_the_most_whatever_addresses_they_come_from_and_a_backup_code_still_works()
    {
        var (app, _, phone, clock) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 1; i <= 5; i++)
            await AssertRefusedAsync(await LoginAsync(app, phone.Wrong(), from: $"203.0.113.{i}"), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);

        // The right code, from an address never seen: refused, and not spent.
        await AssertNoSessionAsync(app, await LoginAsync(app, phone.Next(), from: "198.51.100.9"), HttpStatusCode.TooManyRequests, "second_factor_tries", TriesWords);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.BackupCodes[0], from: "198.51.100.9")).StatusCode);

        clock.Now += CodeThrottle.Window;
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Now, from: "198.51.100.9")).StatusCode);
    }

    [Fact]
    public async Task Text_that_could_never_be_a_code_and_wrong_backup_codes_use_up_no_tries_of_the_persons()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 0; i < 12; i++) await LoginAsync(app, i % 2 == 0 ? "nonsense" : "0000-0000-0000-0000", from: $"203.0.113.{i}");
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Next(), from: "198.51.100.9")).StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_at_a_fresh_sign_in_use_up_none_of_the_tries_for_signing_in()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 1; i <= 5; i++) await SendAsync(admin, HttpMethod.Post, "/api/users/invites", new { displayName = "Someone", isAdmin = false }, code: phone.Wrong(), from: $"203.0.113.{i}");
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", new { displayName = "Someone", isAdmin = false }, code: phone.Next(), from: "198.51.100.9"),
            HttpStatusCode.TooManyRequests, "second_factor_tries",
            "Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone may be using your account: sign out everywhere and change your password.", "code");
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Now, from: "198.51.100.9")).StatusCode);
    }

    [Fact]
    public async Task Every_sign_in_with_a_code_takes_one_of_its_addresss_places_right_or_wrong()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(app, "nonsense", from: "203.0.113.7")).StatusCode);
        await AssertRefusedAsync(await LoginAsync(app, phone.Next(), from: "203.0.113.7"), HttpStatusCode.TooManyRequests, null);
    }

    [Fact]
    public async Task Five_wrong_codes_from_one_address_say_to_use_a_backup_code_and_one_gets_in_from_there()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 0; i < 5; i++)
            await AssertRefusedAsync(await LoginAsync(app, phone.Wrong(), from: "203.0.113.7"), HttpStatusCode.Unauthorized, "second_factor_wrong", WrongWords);
        await AssertNoSessionAsync(app, await LoginAsync(app, phone.Next(), from: "203.0.113.7"), HttpStatusCode.TooManyRequests, "second_factor_tries", TriesWords);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.BackupCodes[0], from: "203.0.113.7")).StatusCode);
    }

    [Fact]
    public async Task A_secret_that_can_no_longer_be_read_lets_nobody_in_and_says_so_but_a_backup_code_works()
    {
        var (app, _, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await LoseTheKeysAsync(app);
        for (var i = 0; i < 7; i++) // it judged nothing, so it uses up no tries
            await AssertNoSessionAsync(app, await LoginAsync(app, phone.Next()), HttpStatusCode.Unauthorized, "second_factor_unreadable", UnreadableWords);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.BackupCodes[0])).StatusCode);
    }

    [Fact]
    public async Task A_wrong_password_answers_the_same_with_and_without_two_step_sign_in_and_a_code_with_one_hash_and_no_look_at_either_table()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await SendAsync(admin, HttpMethod.Post, "/api/users", new { username = MemberName, displayName = "Member", password = MemberPassword }, phone.Next());
        var tables = new TablesRead();
        app.Host.Interceptors.Add(tables);
        var gate = app.Service<PasswordHashingGate>();

        var bodies = new List<string>();
        foreach (var (name, code) in new[] { (AdminUsername, null), (AdminUsername, phone.Next()), (MemberName, null), (MemberName, "123456"), ("nobody.here", "123456") })
        {
            var before = gate.Admitted;
            var response = await LoginAsync(app, code, name, "wrong-password");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(1, gate.Admitted - before);
            bodies.Add(await InviteKit.ProblemWithoutTraceAsync(response));
        }

        Assert.Single(bodies.Distinct());
        Assert.Contains(AuthEndpoints.LoginFailedDetail, bodies[0]);
        Assert.Equal(0, tables.Count);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Now)).StatusCode); // the code sent with a wrong password is not spent
        Assert.NotEqual(0, tables.Count); // and the count does see a read
    }

    [Fact]
    public async Task A_code_sent_by_someone_who_has_it_off_is_ignored()
    {
        var (app, _, _) = await StartAsync();
        await using var _app = app;
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, "nonsense")).StatusCode);
    }

    [Fact]
    public async Task One_only_being_set_up_asks_for_nothing()
    {
        var (app, admin, _) = await StartAsync();
        await using var _app = app;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(("off", 0), await StateAsync(admin));
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app)).StatusCode);
    }

    [Fact]
    public async Task A_disabled_person_is_never_told_of_it()
    {
        var (app, admin, phone, clock) = await StartWithItOnAsync();
        await using var _app = app;
        await SendAsync(admin, HttpMethod.Post, "/api/users", new { username = MemberName, displayName = "Member", password = MemberPassword }, phone.Next());
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        await TurnOnAsync(member, clock, MemberPassword);
        var id = await SessionKit.UserIdAsync(app, MemberName);
        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true });

        await AssertRefusedAsync(await LoginAsync(app, username: MemberName, password: MemberPassword), HttpStatusCode.Unauthorized, null, AuthEndpoints.LoginFailedDetail);
        Assert.True(await IsOnAsync(app, id)); // turning someone off leaves it on for when they are turned back on
    }

    /// <summary>Counts the commands that name either table.</summary>
    private sealed class TablesRead : DbCommandInterceptor
    {
        public int Count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"SecondFactors\"") || command.CommandText.Contains("\"BackupCodes\"")) Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }
}
