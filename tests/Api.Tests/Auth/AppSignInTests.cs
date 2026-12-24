using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SessionKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Single sign-on for the phone app (docs/SPEC.md 4.41): the browser's round trip ends in a code at the app's own address,
/// and the app swaps the code, with the secret only it holds, for a session of its own.
/// </summary>
public class AppSignInTests
{
    // Written out, never read from the code under test: an installed app knows these, so a change here breaks every phone.
    private const string Address = "io.github.pitslug.dosh://signed-in";
    private const string Subject = "phone-subject";

    private sealed record Secret(string Verifier, string Challenge)
    {
        public static Secret New()
        {
            var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            return new Secret(verifier, WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
        }

        public string Start => "/api/auth/oidc/start?app=" + Challenge;
    }

    /// <summary>An app with single sign-on and an administrator with a password, and one linked person to sign in on the phone.</summary>
    private static async Task<(AuthApp App, HttpClient Admin, Guid PersonId)> PhoneAppAsync(TimeProvider? clock = null, params (string, string)[] settings)
    {
        var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc(settings));
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin, await AddUserAsync(app, "phone.person", Subject));
    }

    private static string? CodeIn(HttpResponseMessage callback)
    {
        var location = callback.Headers.Location!.OriginalString;
        return location.StartsWith(Address + "?code=", StringComparison.Ordinal) ? location[(Address.Length + "?code=".Length)..] : null;
    }

    // Written out: the browser's page before the code goes to the app (owner, 21 December 2026).
    private const string ConfirmPath = "/app-sign-in";

    /// <summary>The confirm page as <paramref name="browser"/> loads it, and the one-time value its form carries (null when it has none).</summary>
    private static async Task<(HttpResponseMessage Response, string Html, string? Value)> PageAsync(HttpClient browser)
    {
        var page = await browser.GetAsync(ConfirmPath);
        var html = await page.Content.ReadAsStringAsync();
        var value = Regex.Match(html, "name=\"confirm\" value=\"([A-Za-z0-9_-]+)\"");
        return (page, html, value.Success ? value.Groups[1].Value : null);
    }

    private static Task<HttpResponseMessage> Answer(HttpClient browser, string? value, string answer) =>
        browser.PostAsync(ConfirmPath, new FormUrlEncodedContent([new("confirm", value ?? ""), new("answer", answer)]));

    /// <summary>After a callback that reached the confirm page: loads it and presses <paramref name="answer"/>.</summary>
    private static async Task<HttpResponseMessage> ConfirmAsync(HttpClient browser, HttpResponseMessage callback, string answer = "continue")
    {
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(ConfirmPath, callback.Headers.Location!.OriginalString);
        var (_, _, value) = await PageAsync(browser);
        Assert.NotNull(value);
        return await Answer(browser, value, answer);
    }

    private static async Task<string> CodeAsync(AuthApp app, Secret secret, string subject = Subject)
    {
        var browser = app.Client();
        var confirmed = await ConfirmAsync(browser, await app.RoundTripAsync(browser, secret.Start, subject));
        Assert.Equal(HttpStatusCode.SeeOther, confirmed.StatusCode);
        var code = CodeIn(confirmed);
        Assert.True(code is not null, confirmed.Headers.Location!.OriginalString);
        return code!;
    }

    private static Task<HttpResponseMessage> Swap(HttpClient client, string? code, string? verifier) =>
        client.PostAsJsonAsync("/api/auth/app/session", new { code, verifier });

    private static Task<HttpResponseMessage> Swap(AuthApp app, string? code, string? verifier) => Swap(app.Client(), code, verifier);

    /// <summary>A phone's session cookie, from a whole round trip and swap.</summary>
    private static async Task<string> PhoneCookieAsync(AuthApp app)
    {
        var secret = Secret.New();
        var swapped = await Swap(app, await CodeAsync(app, secret), secret.Verifier);
        Assert.Equal(HttpStatusCode.NoContent, swapped.StatusCode);
        var cookie = CookieFrom(swapped)!;
        Assert.Equal(HttpStatusCode.OK, (await Get(app, cookie)).StatusCode);
        return cookie;
    }

    /// <summary>The one refusal, the same whatever the reason, with no cookie.</summary>
    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(CookieFrom(response));
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("app_code_refused", (string?)body["code"]);
        Assert.Equal("That sign-in has expired or was already used. Start again.", (string?)body["detail"]);
    }

    private static void AssertEndsInTheApp(HttpResponseMessage response, string error)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Address + "?error=" + error, response.Headers.Location!.OriginalString);
        Assert.Null(CookieFrom(response));
    }

    // ---- The handover ----

    [Fact]
    public async Task A_round_trip_from_the_phone_gives_the_browser_no_cookie_and_the_app_one_session_for_its_code()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var browser = app.Client();

        var callback = await app.RoundTripAsync(browser, secret.Start, Subject);
        var confirmed = await ConfirmAsync(browser, callback);

        Assert.Matches("^[A-Za-z0-9_-]{43}$", CodeIn(confirmed));
        Assert.Null(CookieFrom(callback));
        Assert.Null(CookieFrom(confirmed));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);

        var phone = app.Client();
        var swapped = await Swap(phone, CodeIn(confirmed), secret.Verifier);

        Assert.Equal(HttpStatusCode.NoContent, swapped.StatusCode);
        Assert.Equal("phone.person", (await phone.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
        var session = Assert.Single(await SessionsOfAsync(app, personId));
        Assert.Equal(session.Id, SessionIdOf(app, CookieFrom(swapped)!));
        Assert.Single(app.Logs.Lines, l => l.Contains($"Signed in to the app {personId} ", StringComparison.Ordinal));
    }

    // ---- The confirm page (owner, 21 December 2026) ----

    [Fact]
    public async Task The_server_asks_before_the_code_goes_to_the_app_and_names_the_person()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var browser = app.Client();

        var callback = await app.RoundTripAsync(browser, Secret.New().Start, Subject);
        var (page, html, value) = await PageAsync(browser);

        // Nothing reaches the app's address yet, and the code is in neither the address nor the page.
        Assert.Equal(ConfirmPath, callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Sign in to the Dosh app on this phone as phone.person?", html, StringComparison.Ordinal);
        Assert.Contains(">Continue<", html, StringComparison.Ordinal);
        Assert.Contains(">Cancel<", html, StringComparison.Ordinal);
        Assert.NotNull(value);
        Assert.DoesNotContain(Address, html, StringComparison.Ordinal);
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        var policy = string.Join(", ", page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("form-action 'self' io.github.pitslug.dosh:", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        // The browser's own value is a cookie only this page's path gets, kept from scripts and other sites' posts.
        var cookie = Assert.Single(callback.Headers.GetValues("Set-Cookie"), c => c.StartsWith("app_sign_in=", StringComparison.Ordinal));
        Assert.Contains("path=/app-sign-in", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);

        var confirmed = await Answer(browser, value, "continue");

        Assert.Equal(HttpStatusCode.SeeOther, confirmed.StatusCode);
        Assert.NotNull(CodeIn(confirmed));
    }

    [Fact]
    public async Task A_second_press_of_Continue_gets_the_same_answer_and_Cancel_after_it_spends_nothing()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var browser = app.Client();
        await app.RoundTripAsync(browser, secret.Start, Subject);
        var (_, _, value) = await PageAsync(browser);

        // A double tap: the browser may drop the first navigation, so the second must carry the code too.
        var first = await Answer(browser, value, "continue");
        var second = await Answer(browser, value, "continue");
        var cancel = await Answer(browser, value, "cancel");

        Assert.Equal(HttpStatusCode.SeeOther, second.StatusCode);
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal((HttpStatusCode.BadRequest, (Uri?)null), (cancel.StatusCode, cancel.Headers.Location));
        Assert.Single(await SessionIdsOfAsync(app, personId));
        Assert.Equal(HttpStatusCode.NoContent, (await Swap(app, CodeIn(second), secret.Verifier)).StatusCode);
    }

    [Fact]
    public async Task The_persons_name_is_written_as_text_on_the_page()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        await app.Db(async db =>
        {
            (await db.Set<User>().SingleAsync(u => u.Id == personId)).DisplayName = "<b>Pat & \"Co\"</b>";
            await db.SaveChangesAsync();
        });
        var browser = app.Client();
        await app.RoundTripAsync(browser, Secret.New().Start, Subject);

        var (_, html, _) = await PageAsync(browser);

        Assert.Contains("as &lt;b&gt;Pat &amp; &quot;Co&quot;&lt;/b&gt;?", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>Pat", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_ends_the_attempt_spends_the_code_and_ends_the_session_it_started()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var browser = app.Client();
        await app.RoundTripAsync(browser, Secret.New().Start, Subject);
        var (_, _, value) = await PageAsync(browser);
        Assert.Single(await SessionIdsOfAsync(app, personId));

        var cancelled = await Answer(browser, value, "cancel");

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Null(cancelled.Headers.Location);
        Assert.Contains("cancelled", await cancelled.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, app.Service<AppSignInCodes>().Count);
        Assert.Empty(await SessionIdsOfAsync(app, personId));
        // Continue after Cancel releases nothing.
        var late = await Answer(browser, value, "continue");
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Null(late.Headers.Location);
    }

    [Fact]
    public async Task Another_browser_with_the_pages_value_but_not_its_cookie_releases_nothing()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var browser = app.Client();
        await app.RoundTripAsync(browser, Secret.New().Start, Subject);
        var (_, _, value) = await PageAsync(browser);

        var other = await Answer(app.Client(), value, "continue");
        var wrong = await Answer(browser, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "continue");

        Assert.Equal((HttpStatusCode.BadRequest, (Uri?)null), (other.StatusCode, other.Headers.Location));
        Assert.Equal((HttpStatusCode.BadRequest, (Uri?)null), (wrong.StatusCode, wrong.Headers.Location));
        // Neither spent it: the browser that was asked can still say yes.
        var confirmed = await Answer(browser, value, "continue");
        Assert.NotNull(CodeIn(confirmed));
    }

    [Fact]
    public async Task A_page_left_unanswered_for_two_minutes_releases_nothing()
    {
        var clock = new ManualClock();
        var (app, _, _) = await PhoneAppAsync(clock);
        await using var _ = app;
        var browser = app.Client();
        await app.RoundTripAsync(browser, Secret.New().Start, Subject);
        var (_, _, value) = await PageAsync(browser);

        clock.Now += AppSignInCodes.Lifetime;
        var (_, html, after) = await PageAsync(browser);
        var late = await Answer(browser, value, "continue");

        Assert.Null(after);
        Assert.Contains("expired", html, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.BadRequest, (Uri?)null), (late.StatusCode, late.Headers.Location));
    }

    [Fact]
    public async Task The_page_with_no_sign_in_waiting_offers_nothing()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());

        var (page, html, value) = await PageAsync(app.Client());
        var head = await app.Client().SendAsync(new HttpRequestMessage(HttpMethod.Head, ConfirmPath));
        var put = await app.Client().PutAsync(ConfirmPath, new StringContent("x"));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Null(value);
        Assert.Contains("expired", html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, put.StatusCode);
    }

    [Fact]
    public async Task The_start_asks_the_provider_for_a_fresh_sign_in_and_an_ordinary_one_still_does_not()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());

        var phone = await app.Client().GetAsync(Secret.New().Start);
        var website = await app.Client().GetAsync("/api/auth/oidc/start");

        Assert.Equal("0", QueryHelpers.ParseQuery(phone.Headers.Location!.Query)["max_age"]);
        Assert.False(QueryHelpers.ParseQuery(website.Headers.Location!.Query).ContainsKey("max_age"));
    }

    [Fact]
    public async Task The_sign_in_config_says_the_app_can_sign_in_here()
    {
        await using var app = AuthApp.Start();

        Assert.True((bool?)JsonNode.Parse(await app.Client().GetStringAsync("/api/auth/config"))!["appSignIn"]);
    }

    [Fact]
    public async Task A_browser_already_signed_in_keeps_its_own_session_through_a_phones_round_trip()
    {
        var (app, admin, _) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();

        var callback = await app.RoundTripAsync(admin, secret.Start, Subject);

        Assert.Null(CookieFrom(callback));
        Assert.False(ClearsCookie(callback));
        Assert.Equal(AdminUsername, (await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
        Assert.Equal(HttpStatusCode.NoContent, (await Swap(app, CodeIn(await ConfirmAsync(admin, callback)), secret.Verifier)).StatusCode);
    }

    [Fact]
    public async Task Nothing_in_the_request_changes_the_address_the_code_is_sent_to()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;

        var browser = app.Client();
        var callback = await app.RoundTripAsync(browser,
            Secret.New().Start + "&returnUrl=/budget&redirect_uri=https://evil.example.test&scheme=evil", Subject);
        var confirmed = await ConfirmAsync(browser, callback);

        Assert.NotNull(CodeIn(confirmed));
        Assert.Equal(Address.Length + "?code=".Length + 43, confirmed.Headers.Location!.OriginalString.Length);
    }

    // ---- The start's refusals ----

    [Theory]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")] // 42
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")] // 44
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%2B")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%3D")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%C3%A9")] // a letter, but not one of base64url's
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%0A")] // a right one and a newline
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA&app=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task A_challenge_of_any_other_shape_is_400_and_starts_nothing(string challenge)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());

        var start = await app.Client().GetAsync("/api/auth/oidc/start?app=" + challenge);

        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);
        Assert.Null(start.Headers.Location);
    }

    [Fact]
    public async Task Single_sign_on_being_off_ends_in_the_app()
    {
        await using var app = AuthApp.Start();

        AssertEndsInTheApp(await app.Client().GetAsync(Secret.New().Start), "oidc_settings_changed");
    }

    [Fact]
    public async Task Plain_http_ends_in_the_app()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var plain = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://budget.example.test") });

        AssertEndsInTheApp(await plain.GetAsync(Secret.New().Start), "oidc_needs_https");
    }

    [Fact]
    public async Task A_provider_that_cannot_be_used_ends_in_the_app()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        app.Stub.DiscoveryIssuerOverride = "https://impostor.example.test";

        AssertEndsInTheApp(await app.Client().GetAsync(Secret.New().Start), "oidc_failed");
    }

    // ---- The callback's refusals ----

    [Fact]
    public async Task A_token_with_another_nonce_gives_no_code()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        app.Stub.ClaimChanges["nonce"] = "another-nonce";

        AssertEndsInTheApp(await app.RoundTripAsync(app.Client(), Secret.New().Start, Subject), "oidc_failed");
    }

    [Fact]
    public async Task A_person_who_signed_in_at_the_provider_too_long_ago_is_refused_before_a_session_starts()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;

        var callback = await app.RoundTripAsync(app.Client(), Secret.New().Start, Subject, authTime: DateTimeOffset.UtcNow - OidcReauthService.MaxAge - TimeSpan.FromMinutes(1));

        AssertEndsInTheApp(callback, "oidc_reauth_not_fresh");
        Assert.Empty(await SessionIdsOfAsync(app, personId));
    }

    [Fact]
    public async Task A_provider_that_sends_no_sign_in_time_is_let_through()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        app.Stub.ClaimChanges["auth_time"] = null;

        var browser = app.Client();
        Assert.NotNull(CodeIn(await ConfirmAsync(browser, await app.RoundTripAsync(browser, Secret.New().Start, Subject))));
    }

    [Fact]
    public async Task A_sign_in_time_that_cannot_be_read_is_not_taken_for_none()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        app.Stub.ClaimChanges["auth_time"] = "yesterday";

        AssertEndsInTheApp(await app.RoundTripAsync(app.Client(), Secret.New().Start, Subject), "oidc_reauth_not_fresh");
    }

    [Fact]
    public async Task Someone_with_no_account_or_a_disabled_one_is_refused_in_the_app()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        AssertEndsInTheApp(await app.RoundTripAsync(app.Client(), Secret.New().Start, "stranger"), "oidc_no_account");

        await DisableOnlyAsync(app, personId);

        AssertEndsInTheApp(await app.RoundTripAsync(app.Client(), Secret.New().Start, Subject), "oidc_disabled");
    }

    [Fact]
    public async Task A_settings_change_during_the_trip_is_refused_in_the_app()
    {
        var (app, admin, _) = await PhoneAppAsync();
        await using var _ = app;

        var callback = await app.RoundTripAsync(app.Client(), Secret.New().Start, Subject,
            beforeCallback: () => PutSettings(admin, new { oidc = new { label = "Changed meanwhile" } }));

        AssertEndsInTheApp(callback, "oidc_settings_changed");
    }

    [Fact]
    public async Task A_settings_save_committing_just_before_the_callback_saves_is_refused_in_the_app_and_starts_no_session()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var hook = new SaveHook(SaveHook.AddsASession, () => app.Db(async db =>
        {
            var row = await db.Set<Setting>().SingleAsync(s => s.Key == AuthSettingKeys.SettingsVersion);
            row.Value = "99";
            await db.SaveChangesAsync();
        }));
        app.Host.Interceptors.Add(hook);

        var callback = await app.RoundTripAsync(app.Client(), Secret.New().Start, Subject);

        Assert.True(hook.Ran);
        AssertEndsInTheApp(callback, "oidc_settings_changed");
        Assert.Empty(await SessionIdsOfAsync(app, personId));
    }

    [Fact]
    public async Task Saying_no_at_the_provider_ends_in_the_app()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var browser = app.Client();
        var start = await browser.GetAsync(Secret.New().Start);
        var state = QueryHelpers.ParseQuery(start.Headers.Location!.Query)["state"].ToString();

        AssertEndsInTheApp(await browser.GetAsync("/signin-oidc?error=access_denied&state=" + Uri.EscapeDataString(state)), "oidc_failed");
    }

    [Fact]
    public async Task A_state_that_cannot_be_read_ends_on_the_websites_sign_in_page()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());

        var callback = await app.Client().GetAsync("/signin-oidc?code=test-code&state=unreadable");

        Assert.StartsWith("/login?error=", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    // ---- The swap's refusals ----

    [Fact]
    public async Task The_wrong_secret_is_refused_and_spends_the_code()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);

        await AssertRefusedAsync(await Swap(app, code, Secret.New().Verifier));

        await AssertRefusedAsync(await Swap(app, code, secret.Verifier));
    }

    [Fact]
    public async Task An_unknown_or_unreadable_code_or_secret_is_refused_in_the_same_words()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();

        foreach (var code in new[] { null, "", "short", Secret.New().Verifier, new string('A', 100_000), new string('é', 43) })
            await AssertRefusedAsync(await Swap(app, code, secret.Verifier));
        foreach (var verifier in new[] { null, "", "short", secret.Challenge, secret.Verifier + "=", secret.Verifier + "A", new string('A', 100_000), new string('é', 43) })
            await AssertRefusedAsync(await Swap(app, await CodeAsync(app, secret), verifier));
    }

    [Fact]
    public async Task A_code_works_until_it_is_two_minutes_old()
    {
        var clock = new ManualClock();
        var (app, _, _) = await PhoneAppAsync(clock);
        await using var _ = app;
        var secret = Secret.New();
        var inTime = await CodeAsync(app, secret);
        var late = await CodeAsync(app, secret);
        var made = clock.Now;

        clock.Now = made.AddMinutes(2).AddSeconds(-1);
        Assert.Equal(HttpStatusCode.NoContent, (await Swap(app, inTime, secret.Verifier)).StatusCode);

        clock.Now = made.AddMinutes(2);
        await AssertRefusedAsync(await Swap(app, late, secret.Verifier));
    }

    [Fact]
    public async Task A_code_works_once()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);

        Assert.Equal(HttpStatusCode.NoContent, (await Swap(app, code, secret.Verifier)).StatusCode);
        await AssertRefusedAsync(await Swap(app, code, secret.Verifier));
    }

    [Fact]
    public async Task Two_swaps_of_one_code_at_once_give_one_session()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);
        // The second swap runs whole while the first is between taking the code and reading the person.
        HttpResponseMessage? second = null;
        app.Host.Interceptors.Add(new BeforeCommandNaming(personId, async () => second = await Swap(app, code, secret.Verifier)));

        var first = await Swap(app, code, secret.Verifier);

        Assert.NotNull(second);
        await AssertRefusedAsync(second!);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
    }

    /// <summary>Turns the person off and leaves their stamp alone, so only the enabled check can refuse.</summary>
    private static Task DisableOnlyAsync(AuthApp app, Guid id) => app.Db(async db =>
    {
        (await db.Set<User>().SingleAsync(u => u.Id == id)).IsDisabled = true;
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task A_person_disabled_between_the_code_and_the_swap_is_refused()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);

        await DisableOnlyAsync(app, personId);

        await AssertRefusedAsync(await Swap(app, code, secret.Verifier));
    }

    [Fact]
    public async Task A_person_signed_out_everywhere_between_the_code_and_the_swap_is_refused()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var browser = app.Client();
        await app.RoundTripAsync(browser, "/api/auth/oidc/start", Subject);
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/auth/logout/everywhere", null)).StatusCode);

        await AssertRefusedAsync(await Swap(app, code, secret.Verifier));
    }

    [Fact]
    public async Task A_server_restarted_before_the_swap_refuses_the_code()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);

        var restarted = app.Restart(new LogCapture());

        await AssertRefusedAsync(await Swap(AuthApp.Client(restarted), code, secret.Verifier));
    }

    [Fact]
    public async Task The_code_the_secret_and_the_challenge_are_never_logged_even_at_debug()
    {
        var (app, _, _) = await PhoneAppAsync(settings: ("LOG_LEVEL", "debug"));
        await using var _ = app;
        var secret = Secret.New();
        var wrong = Secret.New();
        var code = await CodeAsync(app, secret);
        await Swap(app, code, secret.Verifier);
        var refused = await CodeAsync(app, secret);
        await Swap(app, refused, wrong.Verifier);

        Assert.Contains("/api/auth/app/session", app.Logs.All, StringComparison.Ordinal); // the requests themselves are logged
        foreach (var text in new[] { secret.Verifier, secret.Challenge, wrong.Verifier, code, refused })
            Assert.DoesNotContain(text, app.Logs.All, StringComparison.Ordinal);
    }

    // ---- The phone's session is ended by each thing that ends a browser's ----

    [Fact]
    public async Task Signing_out_on_the_phone_ends_the_session_and_leaves_the_others()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var first = await PhoneCookieAsync(app);
        var second = await PhoneCookieAsync(app);

        Assert.Equal(HttpStatusCode.NoContent, (await Post(app, first, "/api/auth/logout")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(app, second)).StatusCode);
    }

    [Fact]
    public async Task Signing_out_everywhere_in_a_browser_ends_the_phones_session()
    {
        var (app, _, _) = await PhoneAppAsync();
        await using var _ = app;
        var phone = await PhoneCookieAsync(app);
        var browser = app.Client();
        await app.RoundTripAsync(browser, "/api/auth/oidc/start", Subject);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/auth/logout/everywhere", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, phone)).StatusCode);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("password")]
    public async Task An_administrator_disabling_a_person_or_changing_their_password_ends_the_phones_session(string change)
    {
        var (app, admin, personId) = await PhoneAppAsync();
        await using var _ = app;
        var phone = await PhoneCookieAsync(app);

        object body = change == "disabled" ? new { isDisabled = true } : new { password = "a-new-password-1", currentPassword = AdminPassword };
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{personId}", body)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, phone)).StatusCode);
    }

    [Fact]
    public async Task The_phones_session_ends_after_30_days_unused_and_90_days_at_most()
    {
        var clock = InviteKit.WholeSecondClock();
        var (app, _, _) = await PhoneAppAsync(clock);
        await using var _ = app;
        var unused = await PhoneCookieAsync(app);
        var used = await PhoneCookieAsync(app);
        var started = clock.Now;

        foreach (var days in new[] { 20, 40, 60, 80 })
        {
            clock.Now = started.AddDays(days);
            var answer = await Get(app, used);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            used = CookieFrom(answer) ?? used;
            if (days == 40) Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, unused)).StatusCode);
        }

        clock.Now = started + SessionRules.MaxAge;
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, used)).StatusCode);
    }

    [Fact]
    public async Task A_swap_prunes_old_and_surplus_sessions_as_any_sign_in_does()
    {
        var (app, _, personId) = await PhoneAppAsync();
        await using var _ = app;
        var secret = Secret.New();
        var code = await CodeAsync(app, secret);
        var now = DateTimeOffset.UtcNow;
        await AddSessionsAsync(app, personId, Enumerable.Range(1, 25).Select(i => now.AddDays(-i)));

        var swapped = await Swap(app, code, secret.Verifier);

        var left = await SessionIdsOfAsync(app, personId);
        Assert.Equal(SessionRules.MaxPerUser, left.Count);
        Assert.Contains(SessionIdOf(app, CookieFrom(swapped)!)!.Value, left);
    }
}
