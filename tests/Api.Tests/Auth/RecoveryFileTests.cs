using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary><c>AUTH_RESET_ADMIN_PASSWORD_FILE</c>: the way back in, applied once at start-up.</summary>
public sealed class RecoveryFileTests : IDisposable
{
    private const string NewPassword = "recovered-password-1";
    private readonly string _file = Path.Combine(Path.GetTempPath(), "auth-recovery-" + Guid.NewGuid().ToString("N") + ".txt");

    public void Dispose()
    {
        if (File.Exists(_file)) File.Delete(_file);
    }

    private (string, string) FileSetting => (AuthSettings.RecoveryFileKey, _file);

    private static HttpClient Client(WebApplicationFactory<Program> app) => AuthApp.Client(app);

    /// <summary>An OIDC-only instance whose admin is "member.one", demoted and disabled, with password sign-in off.</summary>
    private static async Task<AuthApp> LockedOutInstanceAsync()
    {
        var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true });
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));
        return app;
    }

    [Fact]
    public async Task At_start_up_the_named_user_gets_the_password_is_made_an_enabled_admin_and_is_signed_out_everywhere()
    {
        await using var app = AuthApp.Start(settings: [.. AuthApp.EnvOidc(), ("AUTH_PASSWORD_ENABLED", "true")]);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var member = app.Client();
        await Login(member, "member.one", "member-likes-limes-1");
        await PatchJson(admin, $"/api/users/{memberId}", new { isDisabled = true });
        await File.WriteAllTextAsync(_file, $"member.one\n{NewPassword}\n");

        var logs = new LogCapture();
        var restarted = app.Restart(logs, FileSetting);
        var client = Client(restarted);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, "member.one", NewPassword)).StatusCode);
        Assert.True((await client.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.IsAdmin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(Client(restarted), "member.one", "member-likes-limes-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/auth/me")).StatusCode); // signed out everywhere
        Assert.DoesNotContain(NewPassword, logs.All);
    }

    [Fact]
    public async Task The_way_back_in_takes_a_password_that_would_be_refused_anywhere_else()
    {
        const string obvious = "Password2026!";
        Assert.NotNull(UsernameRules.ValidateNewPassword(obvious, AdminUsername, "Admin One"));
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await File.WriteAllTextAsync(_file, $"{AdminUsername}\n{obvious}\n");

        var restarted = app.Restart(new LogCapture(), FileSetting);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(Client(restarted), AdminUsername, obvious)).StatusCode);
    }

    [Fact]
    public async Task Password_sign_in_is_forced_on_for_that_run_even_when_the_environment_turns_it_off()
    {
        await using var app = AuthApp.Start(settings: [.. AuthApp.EnvOidc(), ("AUTH_PASSWORD_ENABLED", "true")]);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await File.WriteAllTextAsync(_file, $"{AdminUsername}\n{NewPassword}");

        var restarted = app.Restart(new LogCapture(), FileSetting, ("AUTH_PASSWORD_ENABLED", "false"));

        Assert.Equal(HttpStatusCode.NoContent, (await Login(Client(restarted), AdminUsername, NewPassword)).StatusCode);
        var settings = restarted.Services.GetRequiredService<SignInSettingsService>().Current;
        Assert.True(settings.PasswordEnabled.Value);
        Assert.True(settings.PasswordEnabled.FromEnvironment);
    }

    [Fact]
    public async Task The_same_file_is_applied_only_once()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await File.WriteAllTextAsync(_file, $"{AdminUsername}\n{NewPassword}");
        var first = app.Restart(new LogCapture(), FileSetting);
        var signedIn = Client(first);
        await Login(signedIn, AdminUsername, NewPassword);
        var me = await signedIn.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        await PatchJson(signedIn, $"/api/users/{me!.Id}", new { password = "changed-afterwards-1", currentPassword = NewPassword });

        var second = app.Restart(new LogCapture(), FileSetting);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(Client(second), AdminUsername, "changed-afterwards-1")).StatusCode);
        await app.Db(async db => Assert.True(await db.Set<Setting>().AnyAsync(s => s.Key == AuthSettingKeys.RecoveryFileHash)));
    }

    [Fact]
    public async Task An_unknown_username_is_refused_and_logged_and_no_user_is_created()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await File.WriteAllTextAsync(_file, $"nobody.here\n{NewPassword}");
        var logs = new LogCapture();

        var restarted = app.Restart(logs, FileSetting);
        _ = restarted.Services; // start it

        Assert.Contains(logs.Lines, l => l.Contains("names no existing user"));
        await app.Db(async db => Assert.Equal(1, await db.Set<User>().CountAsync()));
        Assert.DoesNotContain(NewPassword, logs.All);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(Client(restarted), "nobody.here", NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Every_start_warns_while_the_setting_is_still_set_and_never_logs_the_password()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await File.WriteAllTextAsync(_file, $"{AdminUsername}\n{NewPassword}");

        for (var start = 0; start < 2; start++)
        {
            var logs = new LogCapture();
            _ = app.Restart(logs, FileSetting).Services;
            Assert.Contains(logs.Lines, l => l.StartsWith("Warning") && l.Contains(AuthSettings.RecoveryFileKey));
            Assert.DoesNotContain(NewPassword, logs.All);
        }
    }

    [Fact]
    public async Task A_recovered_instance_with_password_sign_in_off_in_the_app_gets_it_back_on_for_later_starts()
    {
        await using var app = await LockedOutInstanceAsync();
        await File.WriteAllTextAsync(_file, $"member.one\n{NewPassword}");
        _ = app.Restart(new LogCapture(), FileSetting).Services;

        var later = app.Restart(new LogCapture());

        Assert.True(later.Services.GetRequiredService<SignInSettingsService>().Current.PasswordEnabled.Value);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(Client(later), "member.one", NewPassword)).StatusCode);
    }

    // ---- The Windows app's Reset password (docs/SPEC.md 4.34): the password alone ------------------------------------

    private (string, string) Windows => ("INSTALL_KIND", "windows");

    [Fact]
    public async Task On_the_windows_app_a_reset_sets_only_the_password_and_signs_that_user_out_everywhere()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var member = app.Client();
        await Login(member, "member.one", "member-likes-limes-1");
        var epochBefore = -1;
        await app.Db(async db => epochBefore = (await db.Set<User>().SingleAsync(u => u.Id == memberId)).InviteEpoch);
        await File.WriteAllTextAsync(_file, $"member.one\n{NewPassword}\n");

        var restarted = app.Restart(new LogCapture(), FileSetting, Windows);
        var client = Client(restarted);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, "member.one", NewPassword)).StatusCode);
        Assert.False((await client.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.IsAdmin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/auth/me")).StatusCode); // signed out everywhere
        await app.Db(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.Id == memberId);
            Assert.False(user.IsAdmin);
            Assert.Equal(epochBefore, user.InviteEpoch);
            Assert.False(await db.Set<Setting>().AnyAsync(s => s.Key == AuthSettingKeys.PasswordEnabled));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task On_either_kind_of_install_it_turns_two_step_sign_in_off_for_the_user_it_names_and_nobody_else(bool windows)
    {
        var (app, admin, clock) = await SecondFactorKit.StartAsync();
        await using var _app = app;
        var memberId = await CreateUserAsync(admin, SecondFactorKit.MemberName, SecondFactorKit.MemberPassword);
        var member = app.Client();
        await Login(member, SecondFactorKit.MemberName, SecondFactorKit.MemberPassword);
        await SecondFactorKit.TurnOnAsync(member, clock, SecondFactorKit.MemberPassword);
        await SecondFactorKit.TurnOnAsync(admin, clock);
        await File.WriteAllTextAsync(_file, $"{SecondFactorKit.MemberName}\n{NewPassword}\n");

        var logs = new LogCapture();
        var restarted = windows ? app.Restart(logs, FileSetting, Windows) : app.Restart(logs, FileSetting);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(Client(restarted), SecondFactorKit.MemberName, NewPassword)).StatusCode);
        await app.Db(async db =>
        {
            Assert.DoesNotContain(memberId, await db.Set<SecondFactor>().Select(f => f.UserId).ToListAsync());
            Assert.False(await db.Set<BackupCode>().AnyAsync(c => c.UserId == memberId));
            Assert.Equal((1, 10), (await db.Set<SecondFactor>().CountAsync(), await db.Set<BackupCode>().CountAsync())); // the administrator's own
        });
        Assert.Single(logs.Lines, l => l.Contains($"Two-step sign-in turned off by the recovery file {memberId}"));
        Assert.DoesNotContain("Nothing else was changed", logs.All);
    }

    [Fact]
    public async Task On_the_windows_app_a_reset_leaves_a_turned_off_user_turned_off_and_password_sign_in_as_it_was()
    {
        await using var app = await LockedOutInstanceAsync();
        await File.WriteAllTextAsync(_file, $"member.one\n{NewPassword}");

        var restarted = app.Restart(new LogCapture(), FileSetting, Windows);

        // Not even for this run: the reset changes the password alone.
        Assert.False(restarted.Services.GetRequiredService<SignInSettingsService>().Current.PasswordEnabled.Value);

        await app.Db(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.NormalisedUsername == UsernameRules.Normalise("member.one"));
            Assert.True(user.IsDisabled);
            Assert.False(user.IsAdmin);
            Assert.Equal("false", (await db.Set<Setting>().SingleAsync(s => s.Key == AuthSettingKeys.PasswordEnabled)).Value);
        });
        // The file is still applied once: the password is set.
        await app.Db(async db => Assert.True(await db.Set<Setting>().AnyAsync(s => s.Key == AuthSettingKeys.RecoveryFileHash)));
    }
}
