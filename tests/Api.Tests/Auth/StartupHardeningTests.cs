using System.Net;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Start-up refusals, trusting a proxy and what the start-up summary says (docs/SPEC.md 4.1d). A refusal is a fixed Error
/// line naming the setting, just above the general start-up failure line, and never the value that was refused.
/// </summary>
public sealed class StartupHardeningTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "auth-recovery-" + Guid.NewGuid().ToString("N") + ".txt");

    public void Dispose()
    {
        if (File.Exists(_file)) File.Delete(_file);
    }

    private static string Written(RecordingLogs logs) => string.Join("\n", logs.Records.Select(r => r.Formatted + "\n" + r.Json + "\n" + r.Exception));

    private static void AssertRefusedJustAboveTheFinalLine(RecordingLogs logs, string startsWith)
    {
        var errors = logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.StartsWith(startsWith, errors[^2].Text, StringComparison.Ordinal);
        Assert.StartsWith("The app stopped with an error.", errors[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_up_that_cannot_store_the_settings_version_stops_with_a_fixed_event_and_never_the_failure_message()
    {
        using var app = new LoggedApp(false);
        app.Host.Interceptors.Add(new FailingVersionSeed());

        if (Environment.GetEnvironmentVariable("TEST_POSTGRES") is { Length: > 0 })
        {
            // On Postgres the migration seeded the row, so start-up writes nothing and starts.
            Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync("/api/auth/config")).StatusCode);
            return;
        }
        Assert.ThrowsAny<Exception>(() => app.Client());

        AssertRefusedJustAboveTheFinalLine(app.Logs, "The sign-in settings version could not be stored in the database (DbUpdateException); start-up stopped");
        // What the formatters write: an exception object the logger is handed is never written with its message (6.1).
        Assert.DoesNotContain(FailingVersionSeed.Message, string.Join("\n", app.Logs.Records.Select(r => r.Formatted + "\n" + r.Json)), StringComparison.Ordinal);
    }

    /// <summary>Every save that adds the settings version row fails as a database fault other than the unique key would.</summary>
    private sealed class FailingVersionSeed : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public const string Message = "synthetic-seed-failure-5c2e";

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<Setting>().Any(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Added && e.Entity.Key == AuthSettingKeys.SettingsVersion) == true)
                throw new Microsoft.EntityFrameworkCore.DbUpdateException(Message);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public void Start_up_stops_with_password_sign_in_off_and_single_sign_on_not_set_up()
    {
        using var app = new LoggedApp(false, ("AUTH_PASSWORD_ENABLED", "false"));

        Assert.ThrowsAny<Exception>(() => app.Client());

        AssertRefusedJustAboveTheFinalLine(app.Logs, "No way to sign in: password sign-in is off and single sign-on is not set up. Set AUTH_PASSWORD_ENABLED=true, or finish setting up single sign-on, and restart.");
        Assert.DoesNotContain(app.Logs.Records, r => r.Text.StartsWith("Started", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Start_up_with_password_sign_in_off_succeeds_when_the_recovery_file_is_applied()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "false"));
        await File.WriteAllTextAsync(_file, $"{AuthTestKit.AdminUsername}\nrecovered-password-1\n");

        var restarted = app.Restart(new LogCapture(), (AuthSettings.RecoveryFileKey, _file));

        Assert.Equal(HttpStatusCode.NoContent, (await AuthTestKit.Login(AuthApp.Client(restarted), AuthTestKit.AdminUsername, "recovered-password-1")).StatusCode);
    }

    [Fact]
    public async Task Start_up_succeeds_with_an_issuer_and_client_id_whose_stored_secret_cannot_be_read_and_the_summary_warns()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await app.SetRowsAsync((AuthSettingKeys.OidcIssuer, StubProvider.Issuer), (AuthSettingKeys.OidcClientId, StubProvider.ClientId),
            (AuthSettingKeys.OidcClientSecret, "not-a-protected-value"), (AuthSettingKeys.OidcClientSecretIssuer, StubProvider.Issuer),
            (AuthSettingKeys.PasswordEnabled, "false"));
        var logs = new LogCapture();

        var restarted = app.Restart(logs);
        var config = await AuthApp.Client(restarted).GetAsync("/api/auth/config");

        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        Assert.Contains(logs.Lines, l => l.StartsWith("Warning Budgeting.Api.Startup: The stored single sign-on client secret cannot be read", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("10.0.0.1,not-a-proxy-wombat")]
    [InlineData(",")]
    [InlineData("none,10.0.0.0/8")]
    [InlineData("10.0.0.0/8, none")]
    public void A_malformed_or_empty_trusted_proxies_value_stops_start_up_without_logging_the_value(string value)
    {
        using var app = new LoggedApp(true, ("TRUSTED_PROXIES", value));

        Assert.ThrowsAny<Exception>(() => app.Client());

        AssertRefusedJustAboveTheFinalLine(app.Logs, "TRUSTED_PROXIES has an entry that is neither an address nor a CIDR range; start-up stopped");
        Assert.DoesNotContain("wombat", Written(app.Logs), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Start_up_names_the_trusted_proxies_from_the_default_and_warns_that_the_setting_is_unset()
    {
        using var app = new LoggedApp(true);
        _ = app.Client();

        var line = Assert.Single(app.Logs.Where("Trusted proxies"));
        Assert.Equal("default", line["Source"]);
        Assert.Equal("127.0.0.0/8,::1/128,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,fc00::/7", line["Networks"]);
        var warning = Assert.Single(app.Logs.Records, r => r.Level == LogLevel.Warning && r.Text.StartsWith("TRUSTED_PROXIES is not set", StringComparison.Ordinal));
        Assert.Equal("TRUSTED_PROXIES is not set, so any private address is believed; set TRUSTED_PROXIES to your proxy's fixed address.", warning.Text);
    }

    [Fact]
    public void Start_up_names_the_trusted_proxies_from_the_setting_without_a_warning()
    {
        using var app = new LoggedApp(true, ("TRUSTED_PROXIES", "172.20.0.5"));
        _ = app.Client();

        var line = Assert.Single(app.Logs.Where("Trusted proxies"));
        Assert.Equal(("setting", "172.20.0.5/32"), ((string?)line["Source"], (string?)line["Networks"]));
        Assert.DoesNotContain(app.Logs.Records, r => r.Text.StartsWith("TRUSTED_PROXIES is not set", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("  None ")]
    public void Start_up_says_the_trusted_proxies_setting_is_none_without_a_warning(string setting)
    {
        using var app = new LoggedApp(true, ("TRUSTED_PROXIES", setting));
        _ = app.Client();

        var line = Assert.Single(app.Logs.Where("Trusted proxies"));
        Assert.Equal(("setting", "none"), ((string?)line["Source"], (string?)line["Networks"]));
        Assert.DoesNotContain(app.Logs.Records, r => r.Text.StartsWith("TRUSTED_PROXIES is not set", StringComparison.Ordinal));
    }

    [Fact]
    public void The_data_directory_line_says_whether_the_key_files_are_owner_only()
    {
        using var app = new LoggedApp(true);
        _ = app.Client();

        var data = Assert.Single(app.Logs.Where("Data directory"));
        Assert.Equal("not checked", data["KeyFilesOwnerOnly"]);
    }

    // ---- Forwarded headers from addresses that are not trusted ----

    private static Task<HttpContext> SendAsync(AuthApp app, IPAddress? remote, bool forwarded = true) =>
        app.Factory.Server.SendAsync(c =>
        {
            c.Request.Method = "GET";
            c.Request.Path = "/api/health";
            c.Connection.RemoteIpAddress = remote;
            if (!forwarded) return;
            c.Request.Headers["X-Forwarded-For"] = "198.51.100.77";
            c.Request.Headers["X-Forwarded-Proto"] = "https";
            c.Request.Headers["X-Forwarded-Host"] = "forged-host.example";
        });

    private static List<string> Ignored(AuthApp app) => app.Logs.Lines.Where(l => l.Contains("Forwarded headers ignored", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task The_default_trusts_the_ipv6_unique_local_range()
    {
        await using var app = AuthApp.Start();

        var context = await SendAsync(app, IPAddress.Parse("fd00::1"));

        Assert.Equal("https", context.Request.Scheme);
        Assert.Empty(Ignored(app));
    }

    [Fact]
    public async Task Forwarded_headers_from_an_untrusted_address_are_ignored_and_logged_once_without_any_header_value()
    {
        await using var app = AuthApp.Start();

        var first = await SendAsync(app, IPAddress.Parse("203.0.113.9"));
        await SendAsync(app, IPAddress.Parse("203.0.113.9"));

        Assert.Equal("http", first.Request.Scheme);
        Assert.Equal("203.0.113.9", first.Connection.RemoteIpAddress!.ToString());
        var line = Assert.Single(Ignored(app));
        Assert.Contains("203.0.113.9", line, StringComparison.Ordinal);
        Assert.StartsWith("Warning ", line, StringComparison.Ordinal);
        Assert.DoesNotContain("198.51.100.77", app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain("forged-host", app.Logs.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ipv4_mapped_trusted_proxy_is_trusted_and_an_ipv4_mapped_untrusted_address_is_logged_in_its_ipv4_form()
    {
        await using var app = AuthApp.Start();

        var trusted = await SendAsync(app, IPAddress.Parse("::ffff:10.1.2.3"));
        await SendAsync(app, IPAddress.Parse("::ffff:203.0.113.10"));

        Assert.Equal("https", trusted.Request.Scheme);
        var line = Assert.Single(Ignored(app));
        Assert.Contains(" 203.0.113.10", line, StringComparison.Ordinal);
        Assert.DoesNotContain("::ffff:", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("::ffff:10.9.9.9", "::ffff:10.9.9.9")]
    [InlineData("::ffff:0:0/96", "::ffff:203.0.113.5")]
    [InlineData("::ffff:203.0.113.0/120", "::ffff:203.0.113.5")]
    [InlineData("::/0", "::ffff:203.0.113.5")]
    [InlineData("::/8", "::ffff:203.0.113.5")]
    public async Task Trust_is_judged_on_both_the_mapped_and_the_folded_form(string setting, string remote)
    {
        await using var app = AuthApp.Start(settings: [("TRUSTED_PROXIES", setting)]);

        var context = await SendAsync(app, IPAddress.Parse(remote));

        Assert.Equal("https", context.Request.Scheme);
        Assert.Empty(Ignored(app));
    }

    /// <summary>
    /// .NET 10's own network type compares an IPv4-mapped address with the last 32 bits of an IPv6 range, so the default
    /// fc00::/7 would believe every client whose address starts with 0 or 1, on a server listening on both IPv4 and IPv6.
    /// </summary>
    [Theory]
    [InlineData("::ffff:1.128.0.5")]
    [InlineData("::ffff:0.1.2.3")]
    [InlineData("1.128.0.5")]
    public async Task An_ipv6_range_never_trusts_an_ipv4_client(string remote)
    {
        await using var app = AuthApp.Start();

        var context = await SendAsync(app, IPAddress.Parse(remote));

        Assert.Equal("http", context.Request.Scheme);
        Assert.Equal(IPAddress.Parse(remote).MapToIPv4(), context.Connection.RemoteIpAddress!.MapToIPv4());
        Assert.Single(Ignored(app));
    }

    [Theory]
    [InlineData("0.0.0.0/0", true)]
    [InlineData("::/0", true)]
    [InlineData("10.1.2.3, ::ffff:0:0/96", true)]
    [InlineData("10.0.0.0/8", false)]
    public void Trusting_every_address_is_warned_about_at_start_up(string setting, bool warned)
    {
        using var app = new LoggedApp(true, ("TRUSTED_PROXIES", setting));
        _ = app.Client();

        var warnings = app.Logs.Records.Where(r => r.Level == LogLevel.Warning && r.Text.StartsWith("TRUSTED_PROXIES believes", StringComparison.Ordinal)).Select(r => r.Text).ToList();

        if (warned) Assert.Equal("TRUSTED_PROXIES believes every address, so any visitor can claim to be at another one; set it to your proxy's fixed address.", Assert.Single(warnings));
        else Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("198.51.100.77, ::ffff:1.128.0.5")]
    [InlineData("198.51.100.77, [::ffff:1.128.0.5]:4711")]
    [InlineData("\"198.51.100.77,1.128.0.5\", ::ffff:10.9.9.9", "10.9.9.9")]
    public async Task A_client_a_trusted_proxy_names_in_mapped_form_is_where_the_walk_back_stops(string forwardedFor, string client = "1.128.0.5")
    {
        await using var app = AuthApp.Start();

        var context = await app.Factory.Server.SendAsync(c =>
        {
            c.Request.Method = "GET";
            c.Request.Path = "/api/health";
            c.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:10.1.2.3");
            c.Request.Headers["X-Forwarded-For"] = forwardedFor;
        });

        Assert.Equal(IPAddress.Parse(client), context.Connection.RemoteIpAddress!.MapToIPv4());
    }

    [Fact]
    public async Task At_most_20_distinct_untrusted_addresses_are_logged_in_a_run()
    {
        await using var app = AuthApp.Start();

        for (var i = 1; i <= 21; i++) await SendAsync(app, IPAddress.Parse($"203.0.113.{i}"));

        var lines = Ignored(app);
        Assert.Equal(20, lines.Count);
        Assert.DoesNotContain(lines, l => l.Contains("203.0.113.21 ", StringComparison.Ordinal) || l.EndsWith("203.0.113.21", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_with_no_remote_address_is_not_logged()
    {
        await using var app = AuthApp.Start();

        await SendAsync(app, null);

        Assert.Empty(Ignored(app));
    }

    [Fact]
    public async Task A_request_without_forwarded_headers_is_not_logged()
    {
        await using var app = AuthApp.Start();

        await SendAsync(app, IPAddress.Parse("203.0.113.9"), forwarded: false);

        Assert.Empty(Ignored(app));
    }
}
