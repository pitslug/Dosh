using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

public class SetupTests
{
    [Fact]
    public async Task Config_reports_the_defaults_when_nothing_is_set()
    {
        await using var host = NewHost();
        var config = await NewClient(host).GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config");
        Assert.Equal(new AuthEndpoints.ConfigResponse("Dosh", PasswordEnabled: true, OidcEnabled: false, "Single sign-on", NeedsSetup: true, OidcIconUrl: null, AppSignIn: true, PhoneVersion: false), config);
    }

    [Fact]
    public async Task Config_takes_the_app_name_and_sign_in_options_from_settings()
    {
        await using var host = NewHost(("APP_NAME", "Household"), ("AUTH_PASSWORD_ENABLED", "false"),
            ("OIDC_ISSUER", "https://id.example.test"), ("OIDC_CLIENT_ID", "budget-client"), ("OIDC_LABEL", "Family sign-in"));
        var config = await NewClient(host).GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config");
        Assert.Equal(new AuthEndpoints.ConfigResponse("Household", PasswordEnabled: false, OidcEnabled: true, "Family sign-in", NeedsSetup: true, OidcIconUrl: null, AppSignIn: true, PhoneVersion: false), config);
    }

    [Theory]
    [InlineData("OIDC_ISSUER", "https://id.example.test")]
    [InlineData("OIDC_CLIENT_ID", "budget-client")]
    public async Task Oidc_is_off_unless_both_issuer_and_client_id_are_set(string key, string value)
    {
        await using var host = NewHost((key, value));
        var config = await NewClient(host).GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config");
        Assert.False(config!.OidcEnabled);
    }

    [Fact]
    public async Task Setup_creates_the_first_admin_and_signs_them_in()
    {
        await using var host = NewHost();
        var client = NewClient(host);
        await SetUpAdminAsync(client);

        var me = await client.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.Equal(AdminUsername, me!.Username);
        Assert.True(me.IsAdmin);

        var config = await client.GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config");
        Assert.False(config!.NeedsSetup);
        await host.WithDbAsync(async db => Assert.True(await db.Set<Setting>().AnyAsync(s => s.Key == SettingKeys.SetupComplete)));
    }

    [Fact]
    public async Task A_second_setup_attempt_is_refused()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));

        var second = await PostJson(NewClient(host), "/api/auth/setup", new { username = "intruder", displayName = "Intruder", password = "another-long-password" });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        await host.WithDbAsync(async db => Assert.Equal(1, await db.Set<User>().CountAsync()));
    }

    [Fact]
    public async Task Setup_is_refused_when_password_sign_in_is_turned_off()
    {
        // Single sign-on is set up, since start-up refuses settings that leave no way to sign in.
        await using var host = NewHost(("AUTH_PASSWORD_ENABLED", "false"), ("OIDC_ISSUER", "https://id.example.test"), ("OIDC_CLIENT_ID", "budget-client"));
        var response = await PostJson(NewClient(host), "/api/auth/setup", new { username = "first", displayName = "First", password = "a-long-enough-password" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await host.WithDbAsync(async db => Assert.False(await db.Set<User>().AnyAsync()));
    }

    [Fact]
    public async Task Setup_refuses_a_password_shorter_than_10_characters()
    {
        await using var host = NewHost();
        var response = await PostJson(NewClient(host), "/api/auth/setup", new { username = "first", displayName = "First", password = "123456789" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await host.WithDbAsync(async db => Assert.False(await db.Set<User>().AnyAsync()));
    }

    [Fact]
    public async Task Creating_the_first_admin_fails_cleanly_when_another_attempt_already_inserted_setup_complete()
    {
        // Simulates losing the race: the other attempt's setup_complete row lands after our early check.
        // The insert itself must be refused by the unique key, leaving no user behind.
        await using var host = NewHost();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Setting { Key = SettingKeys.SetupComplete, Value = "elsewhere" });
            await db.SaveChangesAsync();
        });

        var created = await InScopeAsync(host, sp =>
        {
            var user = new User { DisplayName = "Late" };
            user.SetUsername("late");
            return sp.GetRequiredService<FirstUserSetup>().TryCreateFirstAdminAsync(user);
        });

        Assert.False(created);
        await host.WithDbAsync(async db => Assert.False(await db.Set<User>().AnyAsync()));
    }
}
