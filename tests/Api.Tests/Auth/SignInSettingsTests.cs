using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Where sign-in settings come from, the admin endpoints, the write-only secret and the fresh sign-in rule.</summary>
public class SignInSettingsTests
{
    private static Task<HttpResponseMessage> Put(HttpClient client, object body) => AuthTestKit.PutSettings(client, body);

    private static async Task<JsonObject> GetSettings(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    [Fact]
    public async Task A_value_set_in_the_environment_wins_over_the_database_and_is_shown_as_set_by_the_server()
    {
        await using var app = AuthApp.Start(settings: ("OIDC_LABEL", "Server label"));
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await app.SetRowsAsync((AuthSettingKeys.OidcLabel, "Database label"));

        var settings = await GetSettings(admin);

        Assert.Equal("Server label", (string?)settings["oidc"]!["label"]!["value"]);
        Assert.True((bool)settings["oidc"]!["label"]!["fromEnvironment"]!);
    }

    [Fact]
    public async Task A_database_value_applies_when_the_environment_has_none_and_the_default_applies_when_neither_has_one()
    {
        await using var app = AuthApp.Start();
        var client = app.Client();
        await app.SetRowsAsync((AuthSettingKeys.OidcLabel, "Family sign-in"));
        Assert.Equal("Family sign-in", (await client.GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config"))!.OidcLabel);

        await app.SetRowsAsync((AuthSettingKeys.OidcLabel, null));
        Assert.Equal("Single sign-on", (await client.GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config"))!.OidcLabel);
    }

    [Fact]
    public async Task Password_sign_in_turned_off_in_the_database_stops_password_sign_in_and_setup()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));

        Assert.Equal(HttpStatusCode.BadRequest, (await Login(app.Client(), AdminUsername, AdminPassword)).StatusCode);
        Assert.False((await app.Client().GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config"))!.PasswordEnabled);
    }

    [Fact]
    public async Task Changing_a_field_set_in_the_environment_is_409()
    {
        await using var app = AuthApp.Start(settings: ("OIDC_SCOPES", "openid profile"));
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var response = await Put(admin, new { oidc = new { scopes = "openid" } });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task The_settings_endpoints_are_for_admins_only()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var member = app.Client();
        await Login(member, "member.one", "member-likes-limes-1");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/auth/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Put(member, new { oidc = new { label = "x" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/auth/settings/test", new { issuer = StubProvider.Issuer })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().GetAsync("/api/auth/settings")).StatusCode);
    }

    [Fact]
    public async Task The_client_secret_is_write_only_and_stored_encrypted_under_its_own_purpose()
    {
        const string secret = "synthetic-secret-4d1c";
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var put = await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId, clientSecret = secret } });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.DoesNotContain(secret, await put.Content.ReadAsStringAsync());

        var getBody = await (await admin.GetAsync("/api/auth/settings")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(secret, getBody);
        Assert.True((bool)JsonNode.Parse(getBody)!["oidc"]!["secretSet"]!);

        var stored = await app.Db(db => db.Set<Setting>().SingleAsync(s => s.Key == AuthSettingKeys.OidcClientSecret));
        Assert.NotEqual(secret, stored.Value);
        var provider = app.Service<IDataProtectionProvider>();
        Assert.Equal(secret, provider.CreateProtector(SignInSettingsService.SecretPurpose).Unprotect(stored.Value));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => provider.CreateProtector("some.other.purpose").Unprotect(stored.Value));

        Assert.DoesNotContain(secret, app.Logs.All);
    }

    [Fact]
    public async Task A_settings_change_is_logged_with_who_made_it_and_never_the_values()
    {
        const string secret = "synthetic-secret-91ab";
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId, clientSecret = secret, label = "Label value 55" } });

        var line = Assert.Single(app.Logs.Lines, l => l.Contains("Sign-in settings changed"));
        Assert.DoesNotContain(AdminUsername, app.Logs.All); // the acting admin is named by id only
        Assert.Contains("clientSecret", line);
        Assert.DoesNotContain(secret, app.Logs.All);
        Assert.DoesNotContain("Label value 55", line);
        Assert.DoesNotContain(AdminPassword, app.Logs.All);
        Assert.DoesNotContain(StubProvider.Marker, app.Logs.All);
    }

    [Fact]
    public async Task A_sensitive_change_needs_the_current_password_in_the_same_request()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var none = await Put(admin, new { oidc = new { autoCreate = true } });
        Assert.Equal(HttpStatusCode.Forbidden, none.StatusCode);
        Assert.Equal("password", (string?)JsonNode.Parse(await none.Content.ReadAsStringAsync())!["freshSignIn"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await Put(admin, new { currentPassword = "not-the-password", oidc = new { autoCreate = true } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { autoCreate = true } })).StatusCode);
        Assert.True(app.Service<SignInSettingsService>().Current.AutoCreate.Value);
    }

    [Fact]
    public async Task Guessing_the_current_password_in_settings_requests_is_throttled()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await Put(admin, new { currentPassword = "guess-" + i, oidc = new { autoCreate = true } })).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { autoCreate = true } })).StatusCode);
    }

    [Fact]
    public async Task A_change_that_is_not_sensitive_needs_no_password_and_bumps_the_settings_version()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var before = app.Service<SignInSettingsService>().Current.Version;

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { oidc = new { label = "Family sign-in" } })).StatusCode);

        Assert.Equal(before + 1, app.Service<SignInSettingsService>().Current.Version);
        Assert.Equal("Family sign-in", (await admin.GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config"))!.OidcLabel);
    }

    [Fact]
    public async Task A_save_based_on_settings_that_changed_meanwhile_is_refused_and_writes_nothing()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await Put(admin, new { oidc = new { label = "First" } });
        // Another save lands in the database after this request's settings were read.
        await app.Db(async db =>
        {
            var version = await db.Set<Setting>().SingleAsync(s => s.Key == AuthSettingKeys.SettingsVersion);
            version.Value = "99";
            await db.SaveChangesAsync();
        });

        var response = await Put(admin, new { oidc = new { label = "Second" } });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Reload and try again", await response.Content.ReadAsStringAsync());
        await app.Db(async db => Assert.Equal("First", (await db.Set<Setting>().SingleAsync(s => s.Key == AuthSettingKeys.OidcLabel)).Value));
    }

    [Fact]
    public async Task The_settings_read_carries_their_version_and_a_save_answers_with_the_next_one()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var version = (int)(await GetSettings(admin))["version"]!;

        var saved = await admin.PutAsJsonAsync("/api/auth/settings", new { version, oidc = new { label = "Family sign-in" } });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(version + 1, (int)JsonNode.Parse(await saved.Content.ReadAsStringAsync())!["version"]!);
        Assert.Equal(version + 1, (int)(await GetSettings(admin))["version"]!);
    }

    [Fact]
    public async Task A_form_left_open_while_another_admin_saves_is_refused_with_a_code_and_their_change_stands()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "admin.two", "admin-two-likes-limes", isAdmin: true);
        var two = app.Client();
        await Login(two, "admin.two", "admin-two-likes-limes");
        var openedWith = (int)(await GetSettings(admin))["version"]!;
        Assert.Equal(HttpStatusCode.OK, (await two.PutAsJsonAsync("/api/auth/settings", new { version = openedWith, oidc = new { label = "Two's label" } })).StatusCode);

        var stale = await admin.PutAsJsonAsync("/api/auth/settings", new { version = openedWith, oidc = new { scopes = "openid email" } });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var body = JsonNode.Parse(await stale.Content.ReadAsStringAsync())!;
        Assert.Equal("settings_changed", (string?)body["code"]);
        Assert.Equal("The sign-in settings were changed by someone else while you were editing them. Reload and try again.", (string?)body["detail"]);
        var now = app.Service<SignInSettingsService>().Current;
        Assert.Equal("Two's label", now.Label.Value);
        Assert.Equal(SignInSnapshot.DefaultScopes, now.Scopes.Value);
        Assert.Equal(openedWith + 1, now.Version);
    }

    [Fact]
    public async Task A_save_refused_because_the_settings_in_memory_are_stale_reloads_them_so_the_next_save_works()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        // A save committed its version and then failed to reload: the row moved, the snapshot did not.
        await app.Db(async db =>
        {
            var row = await db.Set<Setting>().SingleAsync(s => s.Key == AuthSettingKeys.SettingsVersion); // seeded at start-up
            row.Value = (int.Parse(row.Value, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await db.SaveChangesAsync();
        });

        var refused = await Put(admin, new { oidc = new { label = "First try" } });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("settings_changed", (string?)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["code"]);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { oidc = new { label = "Second try" } })).StatusCode);
        Assert.Equal("Second try", app.Service<SignInSettingsService>().Current.Label.Value);
    }

    [Fact]
    public async Task A_stale_save_that_would_change_nothing_is_refused_too()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var openedWith = (int)(await GetSettings(admin))["version"]!;
        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { oidc = new { label = "Moved on" } })).StatusCode);

        var stale = await admin.PutAsJsonAsync("/api/auth/settings", new { version = openedWith, oidc = new { label = "Moved on" } });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("settings_changed", (string?)JsonNode.Parse(await stale.Content.ReadAsStringAsync())!["code"]);
    }

    [Theory]
    [InlineData("{\"oidc\":{\"label\":\"x\"}}")]
    [InlineData("{\"version\":null,\"oidc\":{\"label\":\"x\"}}")]
    [InlineData("{\"version\":\"1\",\"oidc\":{\"label\":\"x\"}}")]
    [InlineData("{\"version\":-1,\"oidc\":{\"label\":\"x\"}}")]
    [InlineData("{\"version\":1.5,\"oidc\":{\"label\":\"x\"}}")]
    public async Task A_save_without_a_whole_version_number_is_refused_and_writes_nothing(string json)
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var before = app.Service<SignInSettingsService>().Current.Version;

        var response = await admin.PutAsync("/api/auth/settings", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("The field version must be the whole number the settings were read with.", (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]);
        Assert.Equal(before, app.Service<SignInSettingsService>().Current.Version);
    }

    [Fact]
    public async Task A_text_field_holding_a_lone_surrogate_escape_is_refused_as_not_text_never_a_server_error()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var version = app.Service<SignInSettingsService>().Current.Version;
        var json = "{\"version\":" + version + ",\"oidc\":{\"label\":\"x" + (char)92 + "uD800y\"}}";

        var response = await admin.PutAsync("/api/auth/settings", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("The field label must be text or null.", (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]);
        Assert.Equal(version, app.Service<SignInSettingsService>().Current.Version);
    }

    [Fact]
    public async Task A_secret_saved_for_one_issuer_is_not_used_after_the_environment_names_another()
    {
        const string secret = "synthetic-secret-for-a";
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId, clientSecret = secret } })).StatusCode);

        var restarted = app.Restart(new LogCapture(), ("OIDC_ISSUER", "https://other.example.test"), ("OIDC_CLIENT_ID", StubProvider.ClientId), ("OIDC_AUTO_CREATE", "true"));
        var client = AuthApp.Client(restarted);
        await Login(client, AdminUsername, AdminPassword);

        var settings = JsonNode.Parse(await (await client.GetAsync("/api/auth/settings")).Content.ReadAsStringAsync())!;
        Assert.False((bool)settings["oidc"]!["secretSet"]!);
        var options = restarted.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthNames.OidcScheme);
        Assert.Null(options.ClientSecret);

        // Drive a sign-in to the token endpoint and check what was sent.
        var browser = AuthApp.Client(restarted);
        var start = await browser.GetAsync("/api/auth/oidc/start");
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        app.Stub.Next = new StubSignIn("someone", query["nonce"]!, DateTimeOffset.UtcNow);
        await browser.GetAsync($"/signin-oidc?code=test-code&state={Uri.EscapeDataString(query["state"]!)}");
        var tokenRequest = Assert.Single(app.Stub.TokenRequestBodies);
        Assert.DoesNotContain(secret, tokenRequest);
        Assert.DoesNotContain(Uri.EscapeDataString(secret), tokenRequest);
    }

    [Fact]
    public async Task Turning_automatic_account_creation_on_shows_a_warning()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var response = await Put(admin, new { currentPassword = AdminPassword, oidc = new { autoCreate = true } });

        var warnings = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["warnings"]!.AsArray();
        Assert.Equal(SignInSettingsEndpoints.AutoCreateWarning, (string?)Assert.Single(warnings));
    }

    [Fact]
    public async Task Saving_an_issuer_whose_discovery_document_names_another_issuer_is_refused_and_nothing_is_saved()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        app.Stub.DiscoveryIssuerOverride = "https://impostor.example.test";

        var response = await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("different issuer", body);
        Assert.DoesNotContain("impostor", body);
        Assert.False(app.Service<SignInSettingsService>().Current.OidcEnabled);
    }

    [Fact]
    public async Task The_test_call_reports_a_fixed_summary_and_nothing_from_the_provider()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var ok = await admin.PostAsJsonAsync("/api/auth/settings/test", new { issuer = StubProvider.Issuer });
        var okBody = await ok.Content.ReadAsStringAsync();
        Assert.Equal(OidcDiscoveryProbe.Ok, (string?)JsonNode.Parse(okBody)!["detail"]);
        Assert.True((bool)JsonNode.Parse(okBody)!["ok"]!);

        app.Stub.DiscoveryIssuerOverride = "https://impostor.example.test";
        var mismatch = await admin.PostAsJsonAsync("/api/auth/settings/test", new { issuer = StubProvider.Issuer });
        var mismatchBody = await mismatch.Content.ReadAsStringAsync();
        Assert.Equal(OidcDiscoveryProbe.IssuerMismatch, (string?)JsonNode.Parse(mismatchBody)!["detail"]);

        Assert.Contains(app.Stub.Requests, r => r == StubProvider.Issuer + "/.well-known/openid-configuration");
        Assert.All(app.Stub.Requests, r => Assert.EndsWith("/.well-known/openid-configuration", r));
        Assert.DoesNotContain(StubProvider.Marker, okBody + mismatchBody + app.Logs.All);
        Assert.DoesNotContain("impostor", mismatchBody + app.Logs.All);
    }

    [Theory]
    [InlineData("http://id.example.test")]
    [InlineData("ftp://id.example.test")]
    [InlineData("https://id.example.test/?x=1")]
    [InlineData("not a url")]
    public async Task An_issuer_that_is_not_https_or_loopback_http_is_refused_on_save_and_by_the_test_call(string issuer)
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        Assert.Equal(HttpStatusCode.BadRequest, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer, clientId = "x" } })).StatusCode);
        var test = JsonNode.Parse(await (await admin.PostAsJsonAsync("/api/auth/settings/test", new { issuer })).Content.ReadAsStringAsync())!;
        Assert.False((bool)test["ok"]!);
        Assert.Empty(app.Stub.Requests);
    }
}
