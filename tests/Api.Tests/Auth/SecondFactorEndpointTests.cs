using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SecondFactorKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Turning two-step sign-in on and off, its backup codes, and an administrator's off (docs/SPEC.md 4.45).</summary>
public class SecondFactorEndpointTests
{
    private const string StartAgainWords = "That set-up has run out. Start again and scan the new picture.";

    private static Task<HttpResponseMessage> StartSetUpAsync(HttpClient client, string password = AdminPassword) =>
        SendAsync(client, HttpMethod.Post, Base + "/start", new { currentPassword = password });

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string? code) => SendAsync(client, HttpMethod.Post, Base + "/confirm", new { code });

    private static async Task<Phone> StartedAsync(HttpClient client, ManualClock clock) =>
        new(clock, FromBase32((string)(await JsonAsync(await StartSetUpAsync(client)))["secret"]!), []);

    /// <summary>A second person with two-step sign-in on and signed in on their own client.</summary>
    private static async Task<(Guid Id, HttpClient Client, Phone Phone)> MemberAsync(AuthApp app, HttpClient admin, ManualClock clock)
    {
        var id = await CreateUserAsync(admin, MemberName, MemberPassword);
        var client = app.Client();
        await Login(client, MemberName, MemberPassword);
        return (id, client, await TurnOnAsync(client, clock, MemberPassword));
    }

    [Fact]
    public async Task Start_needs_the_password_and_gives_a_secret_and_its_address_and_turns_nothing_on()
    {
        var (app, admin, _) = await StartAsync(settings: [("APP_NAME", "Our Budget")]);
        await using var _app = app;
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, Base + "/start", new { }), HttpStatusCode.Forbidden, null, freshSignIn: "password");
        await AssertRefusedAsync(await StartSetUpAsync(admin, "wrong-password"), HttpStatusCode.Forbidden, null, freshSignIn: "password");

        var response = await StartSetUpAsync(admin);
        var json = await JsonAsync(response);
        var secret = (string)json["secret"]!;
        Assert.Matches("^[A-Z2-7]{32}$", secret);
        Assert.Equal($"otpauth://totp/Our%20Budget:{AdminUsername}?secret={secret}&issuer=Our%20Budget&algorithm=SHA1&digits=6&period=30", (string)json["uri"]!);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal(("off", 0), await StateAsync(admin));
        await app.Db(async db => Assert.DoesNotContain(secret, (await db.Set<SecondFactor>().SingleAsync()).Secret)); // protected where it is kept
    }

    [Fact]
    public async Task Confirm_with_a_wrong_code_changes_nothing_and_the_right_one_turns_it_on_with_ten_backup_codes()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var phone = await StartedAsync(admin, clock);

        foreach (var code in new[] { null, "", "nonsense", "0a1b-2c3d-4e5f-6g7h", phone.Wrong() })
            await AssertRefusedAsync(await ConfirmAsync(admin, code), HttpStatusCode.BadRequest, "second_factor_wrong", "That code is not right. Codes change every 30 seconds and work once.");
        Assert.Equal(("off", 0), await StateAsync(admin));

        var codes = await CodesAsync(await ConfirmAsync(admin, phone.Now));
        Assert.Equal(10, codes.Distinct().Count());
        Assert.Equal(("on", 10), await StateAsync(admin));
        await app.Db(async db => Assert.Equal(codes.Select(c => BackupCodes.Hash(c.Replace("-", ""))).Order(), (await db.Set<BackupCode>().Select(c => c.Hash).ToListAsync()).Order()));
    }

    [Fact]
    public async Task Confirm_takes_only_the_secret_of_the_last_Start()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var first = await StartedAsync(admin, clock);
        var second = await StartedAsync(admin, clock);
        Assert.NotEqual(first.Secret, second.Secret);
        await AssertRefusedAsync(await ConfirmAsync(admin, first.Now), HttpStatusCode.BadRequest, "second_factor_wrong");
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(admin, second.Now)).StatusCode);
    }

    [Fact]
    public async Task Confirm_starts_again_with_nothing_started_after_15_minutes_or_when_the_secret_cannot_be_read()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        await AssertRefusedAsync(await ConfirmAsync(admin, "123456"), HttpStatusCode.Conflict, "second_factor_start_again", StartAgainWords);

        var phone = await StartedAsync(admin, clock);
        clock.Now += TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1);
        await AssertRefusedAsync(await ConfirmAsync(admin, phone.Now), HttpStatusCode.Conflict, "second_factor_start_again", StartAgainWords);

        phone = await StartedAsync(admin, clock);
        await LoseTheKeysAsync(app);
        await AssertRefusedAsync(await ConfirmAsync(admin, phone.Now), HttpStatusCode.Conflict, "second_factor_start_again", StartAgainWords);

        phone = await StartedAsync(admin, clock);
        clock.Now += TimeSpan.FromMinutes(15);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(admin, phone.Now)).StatusCode);
    }

    [Fact]
    public async Task Confirm_takes_five_wrong_codes_and_they_use_up_none_of_the_tries_for_signing_in()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var phone = await StartedAsync(admin, clock);
        for (var i = 0; i < 5; i++) await ConfirmAsync(admin, phone.Wrong());
        await AssertRefusedAsync(await ConfirmAsync(admin, phone.Now), HttpStatusCode.TooManyRequests, "second_factor_tries", "Too many wrong codes. Wait a few minutes and try again.");

        clock.Now += CodeThrottle.Window; // the same Start is over by then, so begin again
        phone = await StartedAsync(admin, clock);
        await ConfirmAsync(admin, phone.Now);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Next())).StatusCode);
    }

    [Fact]
    public async Task Turning_it_on_ends_the_other_sessions_and_keeps_this_one()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var other = await SessionKit.CookieAsync(app, AdminUsername, AdminPassword);

        await TurnOnAsync(admin, clock);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SessionKit.Get(app, other)).StatusCode);
        Assert.Single(await SessionKit.SessionIdsOfAsync(app, await SessionKit.UserIdAsync(app, AdminUsername)));
    }

    [Fact]
    public async Task Start_and_Confirm_are_refused_while_it_is_on()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        const string on = "Two-step sign-in is already on.";
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, Base + "/start", new { currentPassword = AdminPassword }, phone.Next()), HttpStatusCode.Conflict, "second_factor_on", on);
        await AssertRefusedAsync(await ConfirmAsync(admin, phone.Now), HttpStatusCode.Conflict, "second_factor_on", on);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Now)).StatusCode); // neither spent the code or changed the secret
    }

    [Fact]
    public async Task Start_is_refused_while_the_servers_keys_are_not_kept()
    {
        var (app, admin, _) = await StartAsync(keysInDataDir: false);
        await using var _app = app;
        await AssertRefusedAsync(await StartSetUpAsync(admin), HttpStatusCode.Conflict, "second_factor_keys_not_kept",
            "Two-step sign-in cannot be turned on until the server keeps its signing keys. Set DATA_DIR to a kept volume first.");
    }

    [Fact]
    public async Task Someone_with_no_password_or_with_password_sign_in_off_has_none_to_turn_on()
    {
        var (app, admin, _) = await StartAsync(settings: AuthApp.EnvOidc());
        await using var _app = app;
        await SessionKit.AddUserAsync(app, "sso.only", "sso-subject");
        var person = app.Client();
        await app.RoundTripAsync(person, "/api/auth/oidc/start", "sso-subject");

        await AssertAllUnavailable(person);
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));
        await AssertAllUnavailable(admin);

        static async Task AssertAllUnavailable(HttpClient client)
        {
            Assert.Equal(("unavailable", 0), await StateAsync(client));
            const string words = "Two-step sign-in is for people who sign in with a password.";
            await AssertRefusedAsync(await StartSetUpAsync(client), HttpStatusCode.Conflict, "second_factor_unavailable", words);
            await AssertRefusedAsync(await ConfirmAsync(client, "123456"), HttpStatusCode.Conflict, "second_factor_unavailable", words);
            await AssertRefusedAsync(await SendAsync(client, HttpMethod.Post, Base + "/backup-codes", new { }), HttpStatusCode.Conflict, "second_factor_unavailable", words);
        }
    }

    [Fact]
    public async Task New_backup_codes_take_the_place_of_every_old_one()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await LoginAsync(app, phone.BackupCodes[0]);
        var levels = new Undo.TransactionLevels();
        app.Host.Interceptors.Add(levels);

        // They stand in for the authenticator app, so neither the code nor the password alone makes them.
        const string both = "Enter your current password and the code from your authenticator app to make this change.";
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, Base + "/backup-codes", new { }, phone.Next()), HttpStatusCode.Forbidden, null, both, "password_and_code");
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, Base + "/backup-codes", new { currentPassword = AdminPassword }), HttpStatusCode.Forbidden, null, both, "password_and_code");
        var response = await SendAsync(admin, HttpMethod.Post, Base + "/backup-codes", new { currentPassword = AdminPassword }, phone.Now); // not spent by the refusal
        var codes = await CodesAsync(response);

        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal(10, codes.Except(phone.BackupCodes).Count());
        Assert.Contains(System.Data.IsolationLevel.Serializable, levels.Seen); // so of two at once, one set is left
        Assert.Equal(("on", 10), await StateAsync(admin));
        await AssertRefusedAsync(await LoginAsync(app, phone.BackupCodes[1]), HttpStatusCode.Unauthorized, "second_factor_wrong");
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, codes[0])).StatusCode);
    }

    [Fact]
    public async Task New_backup_codes_are_refused_while_it_is_off()
    {
        var (app, admin, _) = await StartAsync();
        await using var _app = app;
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, Base + "/backup-codes", new { currentPassword = AdminPassword }), HttpStatusCode.Conflict,
            "second_factor_off", "Two-step sign-in is off.");
        Assert.Equal(0, await app.Db(db => db.Set<BackupCode>().CountAsync()));
    }

    [Fact]
    public async Task Off_forgets_the_secret_and_the_codes_ends_the_other_sessions_and_keeps_this_one()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var other = SessionKit.CookieFrom(await LoginAsync(app, phone.Next()))!;

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(admin, HttpMethod.Post, Base + "/off", new { currentPassword = AdminPassword }, phone.Next())).StatusCode);

        Assert.Equal(("off", 0), await StateAsync(admin));
        Assert.Equal((0, 0), await app.Db(async db => (await db.Set<SecondFactor>().CountAsync(), await db.Set<BackupCode>().CountAsync())));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SessionKit.Get(app, other)).StatusCode);
        Assert.Single(await SessionKit.SessionIdsOfAsync(app, await SessionKit.UserIdAsync(app, AdminUsername)));
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app)).StatusCode);
    }

    [Fact]
    public async Task Off_does_nothing_when_it_is_off()
    {
        var (app, admin, _) = await StartAsync();
        await using var _app = app;
        var other = await SessionKit.CookieAsync(app, AdminUsername, AdminPassword);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(admin, HttpMethod.Post, Base + "/off", new { currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(admin, HttpMethod.Post, Base + "/off", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SessionKit.Get(app, other)).StatusCode);
    }

    [Fact]
    public async Task An_administrator_turns_it_off_for_someone_else_which_ends_that_persons_sessions_and_not_their_own()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var (id, member, _) = await MemberAsync(app, admin, clock);
        var listed = await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users");
        Assert.Equal([(AdminUsername, false), (MemberName, true)], listed!.Select(u => (u.Username, u.HasSecondFactor)));

        await AssertRefusedAsync(await PostJson(admin, $"/api/users/{id}/second-factor/off", new { }), HttpStatusCode.Forbidden, null, freshSignIn: "password");
        var response = await PostJson(admin, $"/api/users/{id}/second-factor/off", new { currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var person = await response.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>();
        Assert.Equal((id, false), (person!.Id, person.HasSecondFactor));
        Assert.Equal((0, 0), await app.Db(async db => (await db.Set<SecondFactor>().CountAsync(), await db.Set<BackupCode>().CountAsync())));
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/auth/me")).StatusCode);
        Assert.Empty(await SessionKit.SessionIdsOfAsync(app, id));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, username: MemberName, password: MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task An_administrators_off_does_nothing_for_someone_who_has_it_off()
    {
        var (app, admin, _) = await StartAsync();
        await using var _app = app;
        var id = await CreateUserAsync(admin, MemberName, MemberPassword);
        var theirs = await SessionKit.CookieAsync(app, MemberName, MemberPassword);
        Assert.Equal(HttpStatusCode.OK, (await PostJson(admin, $"/api/users/{id}/second-factor/off", new { currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SessionKit.Get(app, theirs)).StatusCode);
    }

    [Fact]
    public async Task An_administrators_off_is_not_for_a_member_nor_for_oneself_nor_for_nobody()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var (id, member, phone) = await MemberAsync(app, admin, clock);
        var adminId = await SessionKit.UserIdAsync(app, AdminUsername);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(member, HttpMethod.Post, $"/api/users/{id}/second-factor/off", new { currentPassword = MemberPassword }, phone.Next())).StatusCode);
        await AssertRefusedAsync(await PostJson(admin, $"/api/users/{adminId}/second-factor/off", new { currentPassword = AdminPassword }), HttpStatusCode.Conflict, null,
            "Turn yours off in your own settings.");
        Assert.Equal(HttpStatusCode.NotFound, (await PostJson(admin, $"/api/users/{Guid.NewGuid()}/second-factor/off", new { currentPassword = AdminPassword })).StatusCode);
        Assert.True(await IsOnAsync(app, id));
    }

    [Fact]
    public async Task An_administrator_setting_someones_password_leaves_theirs_on()
    {
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var (id, _, phone) = await MemberAsync(app, admin, clock);
        var changed = await PatchJson(admin, $"/api/users/{id}", new { password = "another-likes-limes-2", currentPassword = AdminPassword });
        Assert.True((await changed.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>())!.HasSecondFactor);
        await AssertRefusedAsync(await LoginAsync(app, username: MemberName, password: "another-likes-limes-2"), HttpStatusCode.Unauthorized, "second_factor_needed");
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Next(), MemberName, "another-likes-limes-2")).StatusCode);
    }

    [Fact]
    public async Task Nobody_signed_in_gets_nothing()
    {
        var (app, _, _) = await StartAsync();
        await using var _app = app;
        var stranger = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(Base)).StatusCode);
        foreach (var path in new[] { "/start", "/confirm", "/backup-codes", "/off" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostJson(stranger, Base + path, new { })).StatusCode);
    }

    [Fact]
    public async Task Each_event_is_logged_by_id_and_address_and_no_secret_or_code_reaches_the_log_or_any_other_answer()
    {
        const string address = "203.0.113.7";
        var (app, admin, clock) = await StartAsync();
        await using var _app = app;
        var (id, member, theirs) = await MemberAsync(app, admin, clock);
        var adminId = await SessionKit.UserIdAsync(app, AdminUsername);
        var phone = await TurnOnAsync(admin, clock);
        member.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        var answers = new List<HttpResponseMessage>();
        var sent = new List<string>();
        async Task<HttpResponseMessage> Note(string? code, Task<HttpResponseMessage> response)
        {
            if (code is not null) sent.Add(code);
            answers.Add(await response);
            return answers[^1];
        }

        await Note(null, LoginAsync(app, username: MemberName, password: MemberPassword, from: address));
        var wrong = theirs.Wrong();
        await Note(wrong, LoginAsync(app, wrong, MemberName, MemberPassword, address));
        await Note(theirs.BackupCodes[0], LoginAsync(app, theirs.BackupCodes[0], MemberName, MemberPassword, address));
        var next = theirs.Next();
        await Note(next, LoginAsync(app, next, MemberName, MemberPassword, address));
        for (var i = 1; i <= 6; i++) await Note(wrong, SendAsync(member, HttpMethod.Post, Base + "/backup-codes", new { currentPassword = MemberPassword }, wrong));
        await Note(null, member.GetAsync(Base));
        await Note(null, admin.GetAsync("/api/users"));
        next = phone.Next();
        await Note(next, SendAsync(admin, HttpMethod.Post, $"/api/users/{id}/second-factor/off", new { }, next));
        next = phone.Next();
        await Note(next, SendAsync(admin, HttpMethod.Post, Base + "/off", new { currentPassword = AdminPassword }, next));

        var log = app.Logs.All;
        foreach (var (line, times) in new[]
        {
            ($"Two-step sign-in turned on {id} unknown", 1),
            ($"Two-step sign-in code wrong {id} {address}", 1 + CodeThrottle.MaxWrong), // one signing in, the rest at the fresh sign-in
            ($"Two-step sign-in backup code used {id} {address} 9 left", 1),
            ($"Password sign-in succeeded {id} {address}", 2), // the backup code's and the app's, never one refused for its code
            ($"Two-step sign-in: too many wrong codes {id} {address}", 1),
            ($"Two-step sign-in turned off by an administrator {id} {adminId} unknown", 1),
            ($"Two-step sign-in turned off {adminId} unknown", 1),
        })
            Assert.Equal((line, times), (line, app.Logs.Lines.Count(l => l.Contains(line, StringComparison.Ordinal))));

        var texts = await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync()));
        foreach (var secret in new[] { Totp.Base32(phone.Secret), Totp.Base32(theirs.Secret) }.Concat(phone.BackupCodes).Concat(theirs.BackupCodes).Concat(sent).Distinct())
        {
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret.Replace("-", ""), log, StringComparison.OrdinalIgnoreCase);
            Assert.All(texts, t => Assert.DoesNotContain(secret, t, StringComparison.OrdinalIgnoreCase));
        }
        Assert.DoesNotContain("otpauth", log);
        Assert.DoesNotContain(MemberName, log);
    }

    [Fact]
    public void No_record_that_holds_a_secret_or_a_code_writes_it_out_as_text()
    {
        object[] records =
        [
            new AuthEndpoints.LoginRequest("someone", "marker-1", "marker-2"),
            new SecondFactorEndpoints.StartResponse("marker-1", "marker-2"),
            new SecondFactorEndpoints.ConfirmRequest("marker-1"),
            new SecondFactorEndpoints.ProofRequest("marker-1"),
            new SecondFactorEndpoints.BackupCodesResponse(["marker-1"]),
            new SecondFactor { Secret = "marker-1" },
            new BackupCode { Hash = "marker-1" },
        ];
        Assert.All(records, r => Assert.DoesNotContain("marker", r.ToString()));
    }

    [Fact]
    public void Only_the_service_touches_the_two_tables()
    {
        var root = Path.Combine(BankFeed.BankFeedApp.RepoRoot(), "src", "Api");
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin|Migrations)[\\/]") && Regex.IsMatch(File.ReadAllText(f), @"\bSet<(SecondFactor|BackupCode)>|new (SecondFactor|BackupCode)\b"))
            .Select(Path.GetFileName);
        Assert.Equal(["SecondFactorService.cs"], files);
    }
}
