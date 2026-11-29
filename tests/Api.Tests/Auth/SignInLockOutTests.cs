using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The no-lock-out rules, and what changing the issuer does to secrets, links and sessions.</summary>
public class SignInLockOutTests
{
    private static Task<HttpResponseMessage> Put(HttpClient client, object body) => client.PutAsJsonAsync("/api/auth/settings", body);

    private static async Task<Guid> AdminIdAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Id;

    private static Task LinkDirectlyAsync(AuthApp app, Guid userId, string issuer, string subject) =>
        app.Db(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.Id == userId);
            user.OidcIssuer = issuer;
            user.OidcSubject = subject;
            await db.SaveChangesAsync();
        });

    private static Task ConfigureOidcAsync(AuthApp app, string issuer = StubProvider.Issuer) =>
        app.SetRowsAsync((AuthSettingKeys.OidcIssuer, issuer), (AuthSettingKeys.OidcClientId, StubProvider.ClientId));

    [Fact]
    public async Task Password_sign_in_cannot_be_turned_off_before_single_sign_on_is_set_up()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var response = await Put(admin, new { currentPassword = AdminPassword, passwordEnabled = false });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(app.Service<SignInSettingsService>().Current.PasswordEnabled.Value);
    }

    [Fact]
    public async Task Password_sign_in_cannot_be_turned_off_while_the_keys_are_not_kept_in_the_data_directory()
    {
        await using var app = AuthApp.Start(keysInDataDir: false);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await ConfigureOidcAsync(app);
        await LinkDirectlyAsync(app, await AdminIdAsync(admin), StubProvider.Issuer, "admin-subject");

        Assert.False(app.Service<KeyStorageStatus>().KeysInDataDir);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(admin, new { currentPassword = AdminPassword, passwordEnabled = false })).StatusCode);
    }

    [Fact]
    public async Task Password_sign_in_cannot_be_turned_off_by_an_admin_with_no_link_under_the_current_issuer()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await ConfigureOidcAsync(app);
        await LinkDirectlyAsync(app, await AdminIdAsync(admin), "https://old.example.test", "admin-subject");

        Assert.Equal(HttpStatusCode.Conflict, (await Put(admin, new { currentPassword = AdminPassword, passwordEnabled = false })).StatusCode);
    }

    [Fact]
    public async Task Password_sign_in_can_be_turned_off_when_single_sign_on_works_the_keys_are_kept_and_the_admin_is_linked()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await ConfigureOidcAsync(app);
        await LinkDirectlyAsync(app, await AdminIdAsync(admin), StubProvider.Issuer, "admin-subject");

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, passwordEnabled = false })).StatusCode);
        Assert.False(app.Service<SignInSettingsService>().Current.PasswordEnabled.Value);
    }

    [Fact]
    public async Task While_password_sign_in_is_off_the_issuer_client_id_and_secret_cannot_be_changed()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await ConfigureOidcAsync(app);
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));

        Assert.Equal(HttpStatusCode.Conflict, (await Put(admin, new { oidc = new { issuer = "https://other.example.test" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(admin, new { oidc = new { clientId = (string?)null } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(admin, new { oidc = new { clientSecret = "synthetic-secret" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(admin, new { passwordEnabled = true, oidc = new { issuer = "https://other.example.test" } })).StatusCode);
        Assert.Equal(StubProvider.Issuer, app.Service<SignInSettingsService>().Current.Issuer.Value);
    }

    [Fact]
    public async Task A_client_secret_cannot_be_stored_while_the_keys_are_not_kept_in_the_data_directory()
    {
        await using var app = AuthApp.Start(keysInDataDir: false);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var response = await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId, clientSecret = "synthetic-secret" } });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await app.Db(async db => Assert.False(await db.Set<Setting>().AnyAsync(s => s.Key == AuthSettingKeys.OidcClientSecret)));
    }

    [Fact]
    public async Task Changing_the_issuer_clears_the_stored_secret_unless_the_same_request_supplies_one()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId, clientSecret = "first-secret" } });
        Assert.True(app.Service<SignInSettingsService>().Current.SecretSet);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = "https://second.example.test" } })).StatusCode);
        Assert.False(app.Service<SignInSettingsService>().Current.SecretSet);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = "https://third.example.test", clientSecret = "third-secret" } })).StatusCode);
        Assert.Equal("third-secret", app.Service<SignInSettingsService>().Current.ClientSecret);
    }

    [Fact]
    public async Task Changing_the_issuer_ends_the_sessions_of_users_whose_only_way_in_was_the_old_link()
    {
        await using var app = AuthApp.Start(settings: ("OIDC_AUTO_CREATE", "true"));
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await ConfigureOidcAsync(app);

        // A user who signs in only through single sign-on, and one who also has a password.
        var ssoOnly = app.Client();
        Assert.Equal(HttpStatusCode.Redirect, (await app.RoundTripAsync(ssoOnly, "/api/auth/oidc/start", "sso-only")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ssoOnly.GetAsync("/api/auth/me")).StatusCode);
        var both = app.Client();
        var bothId = await CreateUserAsync(admin, "both.ways", "both-password-1");
        await Login(both, "both.ways", "both-password-1");
        await LinkDirectlyAsync(app, bothId, StubProvider.Issuer, "both-subject");

        var settings = JsonNode.Parse(await (await admin.GetAsync("/api/auth/settings")).Content.ReadAsStringAsync())!;
        Assert.Equal(2, (int)settings["oidc"]!["linkedUsers"]!);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = "https://second.example.test" } })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await ssoOnly.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await both.GetAsync("/api/auth/me")).StatusCode);
        var after = JsonNode.Parse(await (await admin.GetAsync("/api/auth/settings")).Content.ReadAsStringAsync())!;
        Assert.Equal(0, (int)after["oidc"]!["linkedUsers"]!);
        // The links are kept but no longer count.
        var users = await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users");
        Assert.All(users!, u => Assert.False(u.HasOidc));
        await app.Db(async db => Assert.Equal(2, await db.Set<User>().CountAsync(u => u.OidcSubject != null)));
    }

    [Fact]
    public async Task An_admin_whose_only_way_in_is_the_current_link_cannot_replace_or_clear_the_issuer_or_clear_the_client_id()
    {
        await using var app = AuthApp.Start();
        var first = app.Client();
        await AuthApp.SetUpAdminAsync(first);
        await ConfigureOidcAsync(app);
        // A second admin with no password, who signs in only through single sign-on.
        var created = await PostJson(first, "/api/users", new { username = "sso.admin", displayName = "SSO Admin", isAdmin = true, currentPassword = AdminPassword });
        var ssoAdminId = (await created.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>())!.Id;
        await LinkDirectlyAsync(app, ssoAdminId, StubProvider.Issuer, "sso-admin-subject");
        var ssoAdmin = app.Client();
        Assert.Equal(HttpStatusCode.Redirect, (await app.RoundTripAsync(ssoAdmin, "/api/auth/oidc/start", "sso-admin-subject")).StatusCode);

        foreach (var oidc in new object[] { new { issuer = "https://second.example.test" }, new { issuer = (string?)null }, new { clientId = (string?)null } })
        {
            var response = await Put(ssoAdmin, new { oidc });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("Set a password", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(StubProvider.Issuer, app.Service<SignInSettingsService>().Current.Issuer.Value);

        // An admin who also has a password may make the same change.
        await LinkDirectlyAsync(app, await AdminIdAsync(first), StubProvider.Issuer, "first-admin-subject");
        Assert.Equal(HttpStatusCode.OK, (await Put(first, new { currentPassword = AdminPassword, oidc = new { issuer = "https://second.example.test" } })).StatusCode);
    }

    [Fact]
    public async Task With_the_client_secret_set_by_the_environment_the_issuer_cannot_be_changed_in_the_app()
    {
        await using var app = AuthApp.Start(settings: ("OIDC_CLIENT_SECRET", "environment-secret"));
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var response = await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId } });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.DoesNotContain("environment-secret", await response.Content.ReadAsStringAsync());
    }
}
