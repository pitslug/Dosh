using System.Net;
using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// The framework judges an ID token's nonce, <c>azp</c> and <c>at_hash</c> only after the event this app does its work in, so the app
/// runs the same check first (docs/SPEC.md 4.1d): a token that fails it saves nothing, whatever kind of round trip it was.
/// </summary>
public class OidcNonceTests
{
    private const string Subject = "nonce-subject";

    /// <summary>Everything a callback could write: people with their links, stamps and sign-in moments, sessions, invites and the settings version.</summary>
    private static Task<string> StoredAsync(AuthApp app) => app.Db(async db =>
    {
        var users = await db.Set<User>().AsNoTracking().OrderBy(u => u.Id).ToListAsync();
        var sessions = await db.Set<Session>().AsNoTracking().OrderBy(s => s.Id).ToListAsync();
        var invites = await db.Set<Invite>().AsNoTracking().OrderBy(i => i.Id).ToListAsync();
        return string.Join('\n', users.Select(u => $"user {u.Id} {u.Username} {u.OidcIssuer} {u.OidcSubject} {u.SessionStamp} {u.LastSignedInAt:O}")
            .Concat(sessions.Select(s => $"session {s.Id} {s.UserId} {s.CreatedAt:O}"))
            .Concat(invites.Select(i => $"invite {i.Id} {i.TokenHash}")));
    });

    private static void SendNonce(AuthApp app, string? nonce) => app.Stub.ClaimChanges["nonce"] = nonce;

    public static TheoryData<string?> BadNonces => new() { "another-nonce", null, "" };

    [Theory]
    [MemberData(nameof(BadNonces))]
    public async Task A_sign_in_with_another_nonce_starts_no_session(string? nonce)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        await SessionKit.AddUserAsync(app, "linked.person", Subject);
        SendNonce(app, nonce);
        var before = await StoredAsync(app);
        var browser = app.Client();

        var callback = await app.RoundTripAsync(browser, "/api/auth/oidc/start", Subject);

        Assert.Equal("/login?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(before, await StoredAsync(app));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(BadNonces))]
    public async Task A_first_sign_in_with_another_nonce_makes_no_account(string? nonce)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));
        await AuthApp.SetUpAdminAsync(app.Client());
        SendNonce(app, nonce);
        var before = await StoredAsync(app);

        var callback = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", Subject);

        Assert.Equal("/login?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(before, await StoredAsync(app));
    }

    [Fact]
    public async Task Another_nonce_never_makes_the_first_administrator()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        SendNonce(app, "another-nonce");
        var before = await StoredAsync(app);

        var callback = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", Subject);

        Assert.Equal("/login?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(before, await StoredAsync(app));
    }

    [Theory]
    [MemberData(nameof(BadNonces))]
    public async Task Linking_with_another_nonce_links_nothing_and_ends_no_session(string? nonce)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var elsewhere = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Login(elsewhere, AdminUsername, AdminPassword)).StatusCode);
        SendNonce(app, nonce);
        var before = await StoredAsync(app);

        var callback = await app.LinkAsync(admin, AdminPassword, Subject, "/settings");

        Assert.Equal("/settings?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(before, await StoredAsync(app));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await elsewhere.GetAsync("/api/auth/me")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(BadNonces))]
    public async Task Joining_with_another_nonce_uses_no_invite_and_makes_no_account(string? nonce)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await InviteKit.CreateInviteAsync(admin);
        SendNonce(app, nonce);
        var before = await StoredAsync(app);
        var joiner = app.Client();

        var callback = await app.JoinAsync(joiner, token, "new.person", Subject);

        Assert.EndsWith("error=oidc_failed", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Equal(before, await StoredAsync(app));

        // The invite still works with the right nonce.
        app.Stub.ClaimChanges.Remove("nonce");
        await app.JoinAsync(joiner, token, "new.person", Subject);
        Assert.Equal(HttpStatusCode.OK, (await joiner.GetAsync("/api/auth/me")).StatusCode);
    }

    /// <summary>A token issued to another client, and one that goes with another access token.</summary>
    public static TheoryData<string, string> OtherLateFaults => new() { { "azp", "another-client" }, { "at_hash", "AAAAAAAAAAAAAAAAAAAAAA" } };

    [Theory]
    [MemberData(nameof(OtherLateFaults))]
    public async Task A_sign_in_with_a_token_meant_for_something_else_starts_no_session(string claim, string value)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));
        await AuthApp.SetUpAdminAsync(app.Client());
        await SessionKit.AddUserAsync(app, "linked.person", Subject);
        app.Stub.ClaimChanges[claim] = value;
        var before = await StoredAsync(app);
        var browser = app.Client();

        foreach (var subject in new[] { Subject, "nobody-yet" })
            Assert.Equal("/login?error=oidc_failed", (await app.RoundTripAsync(browser, "/api/auth/oidc/start", subject)).Headers.Location!.OriginalString);

        Assert.Equal(before, await StoredAsync(app));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(OtherLateFaults))]
    public async Task Linking_with_a_token_meant_for_something_else_links_nothing_and_ends_no_session(string claim, string value)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var elsewhere = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Login(elsewhere, AdminUsername, AdminPassword)).StatusCode);
        app.Stub.ClaimChanges[claim] = value;
        var before = await StoredAsync(app);

        var callback = await app.LinkAsync(admin, AdminPassword, Subject, "/settings");

        Assert.Equal("/settings?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(before, await StoredAsync(app));
        Assert.Equal(HttpStatusCode.OK, (await elsewhere.GetAsync("/api/auth/me")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(OtherLateFaults))]
    public async Task Joining_with_a_token_meant_for_something_else_uses_no_invite_and_makes_no_account(string claim, string value)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await InviteKit.CreateInviteAsync(admin);
        app.Stub.ClaimChanges[claim] = value;
        var before = await StoredAsync(app);

        var callback = await app.JoinAsync(app.Client(), token, "new.person", Subject);

        Assert.EndsWith("error=oidc_failed", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Equal(before, await StoredAsync(app));
    }

    /// <summary>The framework runs the same check again after the app's work: a token that names this client, or says nothing of the access token, passes both.</summary>
    [Theory]
    [InlineData("azp", StubProvider.ClientId)]
    [InlineData("at_hash", null)]
    public async Task A_good_token_passes_both_the_apps_check_and_the_frameworks(string claim, string? value)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        await SessionKit.AddUserAsync(app, "linked.person", Subject);
        app.Stub.ClaimChanges[claim] = value;
        var browser = app.Client();

        await app.RoundTripAsync(browser, "/api/auth/oidc/start", Subject);

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/auth/me")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(BadNonces))]
    public async Task Proving_who_you_are_with_another_nonce_proves_nothing(string? nonce)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var admin = app.Client();
        await app.RoundTripAsync(admin, "/api/auth/oidc/start", "admin-subject");
        SendNonce(app, nonce);
        var before = await StoredAsync(app);

        var callback = await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start?returnUrl=/settings", "admin-subject");

        Assert.Equal("/settings?error=oidc_failed", callback.Headers.Location!.OriginalString);
        // Refused by the app before it looked at the person, not by the framework afterwards.
        Assert.Contains("A single sign-on round trip (Reauth) was refused: oidc_failed.", app.Logs.All, StringComparison.Ordinal);
        Assert.False(callback.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(CookieSetup.CookieName + "=", StringComparison.Ordinal)));
        Assert.Equal(before, await StoredAsync(app));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(BadNonces))]
    public async Task The_phone_app_with_another_nonce_gets_no_session(string? nonce)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        await SessionKit.AddUserAsync(app, "phone.person", Subject);
        SendNonce(app, nonce);
        var before = await StoredAsync(app);
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)))));

        var callback = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start?app=" + challenge, Subject);

        Assert.EndsWith("://signed-in?error=oidc_failed", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Equal(before, await StoredAsync(app));
    }
}
