using System.Net;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

public class SessionTests
{
    [Fact]
    public async Task An_api_call_without_a_session_gets_401_and_no_redirect()
    {
        await using var host = NewHost();
        var response = await NewClient(host).GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task A_signed_in_non_admin_gets_403_from_admin_endpoints_and_no_redirect()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "member.one", "member-likes-limes-1");

        var member = NewClient(host);
        await Login(member, "member.one", "member-likes-limes-1");
        var response = await member.GetAsync("/api/users");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task The_session_cookie_is_httponly_lax_not_secure_over_http_and_lasts_30_days()
    {
        await using var host = NewHost();
        var response = await PostJson(NewClient(host), "/api/auth/setup", new { username = "first", displayName = "First", password = "a-long-enough-password" });

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(CookieSetup.CookieName + "="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);

        var expires = DateTimeOffset.Parse(cookie.Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))[8..]);
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromDays(29.9), TimeSpan.FromDays(30.1));

        var options = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AuthNames.CookieScheme);
        Assert.True(options.SlidingExpiration);
        Assert.Equal(TimeSpan.FromDays(30), options.ExpireTimeSpan);
    }

    [Fact]
    public async Task Logging_out_clears_the_session_cookie_from_the_browser()
    {
        await using var host = NewHost();
        var client = NewClient(host);
        await SetUpAdminAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Disabling_a_user_ends_their_existing_session()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var member = NewClient(host);
        await Login(member, "member.one", "member-likes-limes-1");
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/auth/me")).StatusCode);

        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true });

        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/auth/me")).StatusCode);
    }

    /// <summary>Signs in on a client that does not keep cookies and returns the raw session cookie, as an attacker who copied it would hold it.</summary>
    private static async Task<string> CaptureSessionCookieAsync(TestHost host, string username, string password)
    {
        var response = await Login(host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false }), username, password);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(CookieSetup.CookieName + "=")).Split(';')[0];
    }

    private static Task<HttpResponseMessage> ReplayAsync(TestHost host, string cookie, string path)
    {
        var client = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", cookie);
        return client.SendAsync(request);
    }

    [Fact]
    public async Task A_session_issued_before_an_admin_password_reset_no_longer_works()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var cookie = await CaptureSessionCookieAsync(host, "member.one", "member-likes-limes-1");
        Assert.Equal(HttpStatusCode.OK, (await ReplayAsync(host, cookie, "/api/auth/me")).StatusCode);

        await PatchJson(admin, $"/api/users/{id}", new { password = "member-likes-limes-2", currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.Unauthorized, (await ReplayAsync(host, cookie, "/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_session_issued_before_a_user_was_disabled_still_fails_after_they_are_re_enabled()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var cookie = await CaptureSessionCookieAsync(host, "member.one", "member-likes-limes-1");

        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true });
        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = false, currentPassword = AdminPassword });

        Assert.Equal(HttpStatusCode.Unauthorized, (await ReplayAsync(host, cookie, "/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Changing_only_a_display_name_keeps_existing_sessions()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var cookie = await CaptureSessionCookieAsync(host, "member.one", "member-likes-limes-1");

        await PatchJson(admin, $"/api/users/{id}", new { displayName = "Member One" });

        Assert.Equal(HttpStatusCode.OK, (await ReplayAsync(host, cookie, "/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Removing_admin_rights_takes_effect_on_the_next_request()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "second.admin", "second-likes-limes-1", isAdmin: true);
        var second = NewClient(host);
        await Login(second, "second.admin", "second-likes-limes-1");
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/users")).StatusCode);

        await PatchJson(admin, $"/api/users/{id}", new { isAdmin = false });

        Assert.Equal(HttpStatusCode.Forbidden, (await second.GetAsync("/api/users")).StatusCode);
    }
}
