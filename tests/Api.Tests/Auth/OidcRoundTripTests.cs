using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Whole single-sign-on round trips against the stub provider: run-time reconfiguration, issuer pinning,
/// stale callbacks and sign-in.
/// </summary>
public class OidcRoundTripTests
{
    private static Task<HttpResponseMessage> Put(HttpClient client, object body) => AuthTestKit.PutSettings(client, body);

    [Fact]
    public async Task The_first_sign_in_through_a_provider_set_in_the_environment_works_end_to_end()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var client = app.Client();

        var callback = await app.RoundTripAsync(client, "/api/auth/oidc/start?returnUrl=/budget", "first-subject", preferredUsername: "first.person");

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/budget", callback.Headers.Location!.OriginalString);
        var me = await client.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.Equal(("first.person", true), (me!.Username, me.IsAdmin));
    }

    [Fact]
    public async Task Single_sign_on_configured_in_the_app_is_added_changed_and_removed_without_a_restart()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/auth/oidc/start")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = "first-client" } })).StatusCode);
        var first = await app.Client().GetAsync("/api/auth/oidc/start");
        Assert.Equal("first-client", QueryHelpers.ParseQuery(first.Headers.Location!.Query)["client_id"]);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { clientId = "second-client" } })).StatusCode);
        var second = await app.Client().GetAsync("/api/auth/oidc/start");
        Assert.Equal("second-client", QueryHelpers.ParseQuery(second.Headers.Location!.Query)["client_id"]);

        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = (string?)null } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/auth/oidc/start")).StatusCode);
        Assert.Null(await app.Service<IAuthenticationSchemeProvider>().GetSchemeAsync(AuthNames.OidcScheme));
    }

    /// <summary>
    /// .NET 9 and later would send the request to the provider first, client secret included, wherever its discovery document
    /// offers it. The browser carries it here, as it always has.
    /// </summary>
    [Fact]
    public async Task A_provider_that_offers_pushed_requests_is_still_sent_the_whole_request_by_the_browser()
    {
        await using var app = AuthApp.Start();
        app.Stub.OffersPushedRequests = true;
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = "first-client" } })).StatusCode);

        var start = await app.Client().GetAsync("/api/auth/oidc/start");

        Assert.StartsWith(StubProvider.Issuer + "/authorize", start.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("code", QueryHelpers.ParseQuery(start.Headers.Location!.Query)["response_type"]);
        Assert.DoesNotContain(app.Stub.Requests, r => r.EndsWith("/pushed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Changing_the_issuer_drops_the_cached_discovery_document()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = StubProvider.Issuer, clientId = StubProvider.ClientId } });
        Assert.StartsWith(StubProvider.Issuer + "/authorize", (await app.Client().GetAsync("/api/auth/oidc/start")).Headers.Location!.ToString());

        await Put(admin, new { currentPassword = AdminPassword, oidc = new { issuer = "https://second.example.test" } });

        Assert.StartsWith("https://second.example.test/authorize", (await app.Client().GetAsync("/api/auth/oidc/start")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task A_provider_whose_discovery_document_names_another_issuer_is_never_used_even_when_set_in_the_environment()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        app.Stub.DiscoveryIssuerOverride = "https://impostor.example.test";

        var start = await app.Client().GetAsync("/api/auth/oidc/start");

        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("/login?error=oidc_failed", start.Headers.Location!.OriginalString);
        Assert.DoesNotContain(StubProvider.Marker, app.Logs.All);
    }

    [Fact]
    public async Task A_token_whose_issuer_is_not_the_configured_one_is_refused()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        app.Stub.TokenIssuerOverride = "https://impostor.example.test";
        var client = app.Client();

        var callback = await app.RoundTripAsync(client, "/api/auth/oidc/start", "subject-1");

        Assert.Equal("/login?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task The_handler_accepts_only_the_configured_issuer_whatever_the_discovery_cache_holds()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var options = app.Service<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthNames.OidcScheme);

        Assert.IsType<PinnedIssuerConfigurationManager>(options.ConfigurationManager);
        Assert.Equal([StubProvider.Issuer], options.TokenValidationParameters.ValidIssuers);
        Assert.Equal(OpenIdConnectResponseMode.Query, options.ResponseMode);
    }

    [Fact]
    public async Task A_callback_started_before_the_settings_changed_is_refused()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var client = app.Client();

        var callback = await app.RoundTripAsync(client, "/api/auth/oidc/start", "subject-1",
            beforeCallback: () => Put(admin, new { oidc = new { label = "Changed meanwhile" } }));

        Assert.Equal("/login?error=oidc_settings_changed", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_provider_error_at_the_token_endpoint_never_reaches_the_log_or_the_browser()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        app.Stub.TokenEndpointFails = true;

        var callback = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "subject-1");

        Assert.Equal("/login?error=oidc_failed", callback.Headers.Location!.OriginalString);
        Assert.DoesNotContain(StubProvider.Marker, app.Logs.All);
        Assert.DoesNotContain(StubProvider.Marker, await callback.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task With_password_sign_in_on_and_no_users_a_first_oidc_sign_in_is_sent_to_setup()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("OIDC_AUTO_CREATE", "true")));

        var callback = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "subject-1");

        Assert.Equal("/login?error=oidc_setup_required", callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_sign_in_begun_in_the_phone_version_comes_back_to_it_signed_in()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc(("AUTH_PASSWORD_ENABLED", "false")));
        var client = app.Client();

        var callback = await app.RoundTripAsync(client, "/api/auth/oidc/start?returnUrl=/phone/", "first-subject", preferredUsername: "first.person");

        Assert.Equal("/phone/", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    /// <summary>The website's sign-in page is outside the phone's home-screen app (docs/SPEC.md 4.44).</summary>
    [Fact]
    public async Task A_sign_in_begun_in_the_phone_version_and_refused_at_the_callback_comes_back_to_it_with_the_code()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());

        var refused = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start?returnUrl=/phone/", "a-stranger");
        Assert.Equal("/phone/?error=oidc_no_account", refused.Headers.Location!.OriginalString);

        app.Stub.TokenEndpointFails = true;
        var failed = await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start?returnUrl=/phone/", "a-stranger");
        Assert.Equal("/phone/?error=oidc_failed", failed.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_sign_in_begun_in_the_phone_version_whose_provider_cannot_be_used_comes_back_to_it_with_the_code()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        app.Stub.DiscoveryIssuerOverride = "https://impostor.example.test";

        var start = await app.Client().GetAsync("/api/auth/oidc/start?returnUrl=/phone/");

        Assert.Equal("/phone/?error=oidc_failed", start.Headers.Location!.OriginalString);
    }

    /// <summary>A page left open since before single sign-on was turned off: a problem body would strand a home-screen app.</summary>
    [Fact]
    public async Task A_sign_in_begun_in_the_phone_version_while_single_sign_on_is_off_comes_back_to_it_with_the_code()
    {
        await using var app = AuthApp.Start();

        var start = await app.Client().GetAsync("/api/auth/oidc/start?returnUrl=/phone/");

        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("/phone/?error=oidc_settings_changed", start.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/auth/oidc/start?returnUrl=/budget")).StatusCode);
    }

    [Fact]
    public async Task A_callback_whose_cookie_has_gone_still_comes_back_to_the_phone_version_and_one_with_no_readable_state_to_the_website()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var start = await app.Client().GetAsync("/api/auth/oidc/start?returnUrl=/phone/");
        var state = QueryHelpers.ParseQuery(start.Headers.Location!.Query)["state"].ToString();

        var noCookie = await app.Client().GetAsync($"/signin-oidc?code=test-code&state={Uri.EscapeDataString(state)}");
        Assert.Equal("/phone/?error=oidc_failed", noCookie.Headers.Location!.OriginalString);

        var noState = await app.Client().GetAsync("/signin-oidc?code=test-code&state=unreadable");
        Assert.Equal("/login?error=oidc_settings_changed", noState.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/")]
    [InlineData("/phone")]
    [InlineData("/phone/x")]
    [InlineData("/phone/?a=b")]
    [InlineData("//phone/")]
    [InlineData("https://phone/")]
    public void A_refused_sign_in_with_any_other_return_goes_to_the_websites_sign_in_page(string? returnUrl) =>
        Assert.Equal("/login?error=oidc_failed", OidcSetup.FailureTarget(OidcFlowMode.SignIn, returnUrl, OidcSetup.ErrorFailed));
}
