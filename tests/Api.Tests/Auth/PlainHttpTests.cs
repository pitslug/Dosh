using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// A single-sign-on round trip is never started on a request the server sees as plain HTTP, unless the host is loopback
/// (docs/SPEC.md 4.1d): over plain HTTP the browser drops the Secure correlation cookie, so say why instead.
/// </summary>
public class PlainHttpTests
{
    private const string Words = "Single sign-on needs HTTPS. Open this site at its https address; if it is behind a reverse proxy, add the proxy to TRUSTED_PROXIES.";

    private static HttpClient At(AuthApp app, string baseAddress) =>
        app.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri(baseAddress) });

    private static async Task AssertRefusedAsJsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("oidc_needs_https", (string?)body["code"]);
        Assert.Equal(Words, (string?)body["detail"]);
    }

    [Fact]
    public async Task Each_of_the_four_starts_over_plain_http_on_a_host_that_is_not_loopback_is_refused_with_oidc_needs_https()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = At(app, "http://budget.example.test");
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await InviteKit.CreateInviteAsync(admin);

        var signIn = await At(app, "http://budget.example.test").GetAsync("/api/auth/oidc/start?returnUrl=/budget");
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.Equal("/login?error=oidc_needs_https", signIn.Headers.Location!.OriginalString);

        var phone = await At(app, "http://budget.example.test").GetAsync("/api/auth/oidc/start?returnUrl=/phone/");
        Assert.Equal("/phone/?error=oidc_needs_https", phone.Headers.Location!.OriginalString);

        var reauth = await admin.GetAsync("/api/auth/oidc/reauth/start?returnUrl=/settings");
        Assert.Equal(HttpStatusCode.Redirect, reauth.StatusCode);
        Assert.Equal("/settings?error=oidc_needs_https", reauth.Headers.Location!.OriginalString);

        await AssertRefusedAsJsonAsync(await admin.PostAsJsonAsync("/api/auth/oidc/link/start", new { currentPassword = AdminPassword, returnUrl = "/settings" }));
        await AssertRefusedAsJsonAsync(await InviteKit.JoinStart(At(app, "http://budget.example.test"), token, "new.person"));
        Assert.DoesNotContain(app.Stub.Requests, r => r.EndsWith("/authorize", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://[::1]")]
    [InlineData("https://budget.example.test")]
    public async Task A_loopback_host_or_https_is_exempt(string baseAddress)
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());

        var start = await At(app, baseAddress).GetAsync("/api/auth/oidc/start");

        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.StartsWith(StubProvider.Issuer + "/authorize", start.Headers.Location!.ToString());
    }

    [Fact]
    public async Task The_sign_in_settings_carry_the_warning_only_over_plain_http_to_a_host_that_is_not_loopback()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var plain = At(app, "http://budget.example.test");
        await AuthApp.SetUpAdminAsync(plain);
        var secure = At(app, "https://budget.example.test");
        var loopback = At(app, "http://localhost");
        await Login(secure, AdminUsername, AdminPassword);
        await Login(loopback, AdminUsername, AdminPassword);

        async Task<List<string>> WarningsAsync(HttpClient client) =>
            JsonNode.Parse(await client.GetStringAsync("/api/auth/settings"))!["warnings"]!.AsArray().Select(w => (string)w!).ToList();

        Assert.Contains(Words, await WarningsAsync(plain));
        Assert.DoesNotContain(Words, await WarningsAsync(secure));
        Assert.DoesNotContain(Words, await WarningsAsync(loopback));
    }
}
