using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The callback's settings check, the issuer test call's own limit and the back channel's size cap (docs/SPEC.md 4.1d).</summary>
public class OidcHardeningTests
{
    [Fact]
    public async Task A_callback_after_the_version_row_moved_but_before_the_settings_were_reloaded_is_refused_and_the_next_round_trip_passes()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));
        await AuthApp.SetUpAdminAsync(app.Client());
        // A save that committed its new version and then failed to reload: the row moved, the snapshot did not.
        app.Stub.BeforeToken = () => app.Db(async db =>
        {
            var row = await db.Set<Setting>().SingleOrDefaultAsync(s => s.Key == AuthSettingKeys.SettingsVersion);
            var next = (int.Parse(row?.Value ?? "0", CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
            if (row is null) db.Add(new Setting { Key = AuthSettingKeys.SettingsVersion, Value = next });
            else row.Value = next;
            await db.SaveChangesAsync();
        });
        var first = app.Client();

        var refused = await app.RoundTripAsync(first, "/api/auth/oidc/start", "subject-1");

        Assert.Null(app.Stub.BeforeToken);
        Assert.Equal("/login?error=oidc_settings_changed", refused.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/auth/me")).StatusCode);

        var second = app.Client();
        var passed = await app.RoundTripAsync(second, "/api/auth/oidc/start", "subject-1");

        Assert.Equal("/", passed.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task The_issuer_test_call_is_limited_in_its_own_throttle_and_exhausting_it_does_not_limit_password_sign_in()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        for (var i = 0; i < ProbeThrottle.MaxCalls; i++)
            Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/auth/settings/test", new { issuer = StubProvider.Issuer })).StatusCode);
        var requestsBefore = app.Stub.Requests.Count;

        var limited = await admin.PostAsJsonAsync("/api/auth/settings/test", new { issuer = StubProvider.Issuer });

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("Too many provider tests. Wait a few minutes and try again.", (string?)JsonNode.Parse(await limited.Content.ReadAsStringAsync())!["detail"]);
        Assert.Equal(requestsBefore, app.Stub.Requests.Count);
        Assert.Contains(app.Logs.Lines, l => l.Contains("Provider test throttled", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NoContent, (await SessionKit.Login(app, AdminUsername, AdminPassword)).StatusCode);
    }

    [Fact]
    public void The_issuer_test_call_limit_is_a_fixed_window_for_the_whole_instance()
    {
        var clock = new ManualClock();
        var throttle = new ProbeThrottle(clock);
        for (var i = 0; i < ProbeThrottle.MaxCalls; i++) Assert.True(throttle.TryReserve());
        Assert.False(throttle.TryReserve());

        clock.Now += ProbeThrottle.Window;

        Assert.True(throttle.TryReserve());
    }

    [Fact]
    public async Task An_oversized_discovery_document_fails_the_round_trip()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        app.Stub.DiscoveryPadding = 300 * 1024;

        var start = await app.Client().GetAsync("/api/auth/oidc/start");

        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("/login?error=oidc_failed", start.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_oversized_key_set_fails_the_round_trip()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        app.Stub.KeySetPadding = 300 * 1024;

        var start = await app.Client().GetAsync("/api/auth/oidc/start");

        Assert.Equal("/login?error=oidc_failed", start.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_oversized_token_response_fails_the_round_trip()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        app.Stub.TokenPadding = 300 * 1024;
        var client = app.Client();

        var callback = await app.RoundTripAsync(client, "/api/auth/oidc/start", "subject-1");

        Assert.Equal("/login?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_discovery_document_under_the_cap_still_works()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        app.Stub.DiscoveryPadding = 200 * 1024;

        var start = await app.Client().GetAsync("/api/auth/oidc/start");

        Assert.StartsWith(StubProvider.Issuer + "/authorize", start.Headers.Location!.ToString());
    }
}
