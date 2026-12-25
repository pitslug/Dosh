using Budgeting.Api.Auth;
using Budgeting.Api.Infrastructure;
using Microsoft.Extensions.Configuration;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// <c>AUTH_RESET_OUTCOME_FILE</c> (docs/SPEC.md 4.34 "Reset password" and 6): recovery writes its outcome there as one word,
/// which the Windows app reads (<c>Budgeting.Tray.Rules.ResetRequest.OutcomeWords</c>). Nothing is written when recovery is
/// not set, or when the outcome file is not.
/// </summary>
public sealed class RecoveryOutcomeFileTests : IDisposable
{
    private const string NewPassword = "recovered-password-1";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "auth-outcome-" + Guid.NewGuid().ToString("N"));

    public RecoveryOutcomeFileTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Request => Path.Combine(_folder, "reset.txt");
    private string Outcome => Path.Combine(_folder, "reset-outcome.txt");

    private (string, string)[] Settings => [(AuthSettings.RecoveryFileKey, Request), ("AUTH_RESET_OUTCOME_FILE", Outcome)];

    private static async Task<AuthApp> InstanceAsync()
    {
        var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        return app;
    }

    /// <summary>The outcome file's bytes as one word: UTF-8 with no byte order mark and nothing after the word.</summary>
    private string Word()
    {
        var bytes = File.ReadAllBytes(Outcome);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no byte order mark");
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    private void OnlyTheseFiles(params string[] names) =>
        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.GetFiles(_folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    [Fact]
    public async Task An_applied_reset_writes_applied()
    {
        await using var app = await InstanceAsync();
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\n{NewPassword}\n0123456789abcdef0123456789abcdef\n");

        _ = app.Restart(new LogCapture(), Settings).Services;

        Assert.Equal("applied", Word());
        OnlyTheseFiles("reset.txt", "reset-outcome.txt"); // no temporary file left beside it
    }

    [Fact]
    public async Task A_reset_naming_no_user_writes_unknown_user()
    {
        await using var app = await InstanceAsync();
        await File.WriteAllTextAsync(Request, $"nobody.here\n{NewPassword}\n");

        _ = app.Restart(new LogCapture(), Settings).Services;

        Assert.Equal("unknown_user", Word());
    }

    [Fact]
    public async Task A_reset_with_a_short_password_writes_invalid()
    {
        await using var app = await InstanceAsync();
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\nshort\n");

        _ = app.Restart(new LogCapture(), Settings).Services;

        Assert.Equal("invalid", Word());
    }

    [Fact]
    public async Task A_reset_file_that_does_not_exist_writes_missing()
    {
        await using var app = await InstanceAsync();

        _ = app.Restart(new LogCapture(), Settings).Services;

        Assert.Equal("missing", Word());
    }

    [Fact]
    public async Task A_reset_file_applied_before_writes_already_applied_over_the_earlier_outcome()
    {
        await using var app = await InstanceAsync();
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\n{NewPassword}\n");
        _ = app.Restart(new LogCapture(), Settings).Services;
        Assert.Equal("applied", Word());

        _ = app.Restart(new LogCapture(), Settings).Services;

        Assert.Equal("already_applied", Word());
        OnlyTheseFiles("reset.txt", "reset-outcome.txt");
    }

    [Fact]
    public async Task With_no_reset_set_nothing_is_written()
    {
        await using var app = await InstanceAsync();

        _ = app.Restart(new LogCapture(), ("AUTH_RESET_OUTCOME_FILE", Outcome)).Services;

        OnlyTheseFiles();
    }

    [Fact]
    public async Task With_the_outcome_file_unset_a_reset_writes_nothing_else()
    {
        await using var app = await InstanceAsync();
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\n{NewPassword}\n");

        var logs = new LogCapture();
        _ = app.Restart(logs, (AuthSettings.RecoveryFileKey, Request)).Services;

        OnlyTheseFiles("reset.txt");
        Assert.Contains(logs.Lines, l => l.Contains("The recovery file was applied"));
    }

    [Fact]
    public void The_outcome_file_setting_is_a_path_and_never_read_as_a_secret_file()
    {
        // NAME_FILE normally means "read this file as NAME"; the outcome file does not exist until recovery writes it.
        var config = new ConfigurationBuilder()
            .AddSecretFiles(new System.Collections.Hashtable { ["AUTH_RESET_OUTCOME_FILE"] = Outcome })
            .Build();

        Assert.Null(config["AUTH_RESET_OUTCOME"]);
        Assert.False(File.Exists(Outcome));
    }

    // ---- The Windows app: the password alone, and words that say whether the person can then sign in ----------------

    private (string, string)[] WindowsSettings => [.. Settings, ("INSTALL_KIND", "windows")];

    [Fact]
    public async Task On_the_windows_app_a_reset_for_an_enabled_user_with_password_sign_in_on_writes_applied()
    {
        await using var app = await InstanceAsync();
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\n{NewPassword}\n");

        _ = app.Restart(new LogCapture(), WindowsSettings).Services;

        Assert.Equal("applied", Word());
    }

    [Fact]
    public async Task On_the_windows_app_a_reset_for_a_turned_off_user_writes_applied_turned_off()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.two", "member-likes-limes-2");
        Assert.True((await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true })).IsSuccessStatusCode);
        await File.WriteAllTextAsync(Request, $"member.two\n{NewPassword}\n");

        _ = app.Restart(new LogCapture(), WindowsSettings).Services;

        Assert.Equal("applied_turned_off", Word());
    }

    [Fact]
    public async Task On_the_windows_app_a_reset_while_password_sign_in_is_off_writes_applied_password_off()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\n{NewPassword}\n");

        _ = app.Restart(new LogCapture(), WindowsSettings).Services;

        Assert.Equal("applied_password_off", Word());
    }

    [Fact]
    public async Task On_the_windows_app_password_sign_in_turned_off_in_the_environment_counts_too()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        await File.WriteAllTextAsync(Request, $"{AdminUsername}\n{NewPassword}\n");

        _ = app.Restart(new LogCapture(), [.. WindowsSettings, ("AUTH_PASSWORD_ENABLED", "false")]).Services;

        Assert.Equal("applied_password_off", Word());
    }

    [Fact]
    public async Task On_a_server_a_turned_off_user_is_turned_back_on_so_the_outcome_is_applied()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.three", "member-likes-limes-3");
        Assert.True((await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true })).IsSuccessStatusCode);
        await File.WriteAllTextAsync(Request, $"member.three\n{NewPassword}\n");

        _ = app.Restart(new LogCapture(), Settings).Services;

        Assert.Equal("applied", Word());
    }
}
