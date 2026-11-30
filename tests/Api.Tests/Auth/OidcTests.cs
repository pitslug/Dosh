using System.Net;
using System.Text;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

public class OidcTests
{
    private const string Issuer = "https://id.example.test";
    private const string ClientId = "budget-client";
    private const string ClientSecret = "synthetic-client-secret";

    /// <summary>
    /// By default password sign-in is off, so the first OIDC identity becomes the admin and later identities
    /// follow the auto-create rule.
    /// </summary>
    private static TestHost OidcHost(bool autoCreate = false, bool passwordEnabled = false) => NewHost(
        ("OIDC_ISSUER", Issuer), ("OIDC_CLIENT_ID", ClientId), ("OIDC_CLIENT_SECRET", ClientSecret),
        ("OIDC_AUTO_CREATE", autoCreate ? "true" : "false"), ("AUTH_PASSWORD_ENABLED", passwordEnabled ? "true" : "false"));

    /// <summary>Answers the discovery and key requests the OIDC handler makes, so no real provider is needed.</summary>
    private sealed class StubIssuer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/.well-known/openid-configuration" => $$"""
                    {
                      "issuer": "{{Issuer}}",
                      "authorization_endpoint": "{{Issuer}}/authorize",
                      "token_endpoint": "{{Issuer}}/token",
                      "jwks_uri": "{{Issuer}}/jwks",
                      "response_types_supported": ["code"],
                      "subject_types_supported": ["public"],
                      "id_token_signing_alg_values_supported": ["RS256"],
                      "code_challenge_methods_supported": ["S256"]
                    }
                    """,
                "/jwks" => """{ "keys": [] }""",
                _ => null,
            };
            var response = json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            return Task.FromResult(response);
        }
    }

    private sealed class StubIssuerFactory : OidcHttpHandlerFactory
    {
        public override HttpMessageHandler Create() => new StubIssuer();
    }

    // Through OidcHttpHandlerFactory, as every outbound request to a provider goes: the app builds the back channel itself.
    private static WebApplicationFactory<Program> WithStubIssuer(TestHost host) =>
        host.WithWebHostBuilder(b => b.ConfigureServices(services => services.AddSingleton<OidcHttpHandlerFactory>(new StubIssuerFactory())));

    [Fact]
    public async Task Start_redirects_to_the_configured_issuers_authorisation_endpoint_using_code_flow_with_pkce()
    {
        await using var host = OidcHost();
        var client = WithStubIssuer(host).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/auth/oidc/start?returnUrl=/budget");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal($"{Issuer}/authorize", location.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal(ClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.Equal("http://localhost/signin-oidc", query["redirect_uri"]);
        Assert.Equal(["email", "openid", "profile"], query["scope"].ToString().Split(' ').Order());
        Assert.DoesNotContain(ClientSecret, location.ToString());
    }

    [Fact]
    public async Task The_handler_is_configured_for_the_standard_callback_and_keeps_no_tokens()
    {
        await using var host = OidcHost();
        var options = host.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthNames.OidcScheme);

        Assert.Equal("/signin-oidc", options.CallbackPath);
        Assert.True(options.UsePkce);
        Assert.Equal("code", options.ResponseType);
        Assert.False(options.SaveTokens);
        Assert.Equal(Issuer, options.Authority);
        Assert.Equal(AuthNames.CookieScheme, options.SignInScheme);
    }

    [Fact]
    public async Task With_oidc_unset_no_oidc_scheme_is_registered()
    {
        await using var host = NewHost();
        var schemes = host.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Null(await schemes.GetSchemeAsync(AuthNames.OidcScheme));
    }

    private static Task<OidcSignInResult> ResolveAsync(TestHost host, OidcIdentity identity) =>
        InScopeAsync(host, sp => sp.GetRequiredService<OidcAccountService>().ResolveAsync(identity));

    private static OidcIdentity Identity(string subject, string? preferredUsername = null, string issuer = Issuer) =>
        new(issuer, subject, preferredUsername, Name: null);

    [Fact]
    public async Task With_password_sign_in_on_and_no_users_an_oidc_sign_in_is_refused_until_setup_is_done()
    {
        await using var host = OidcHost(autoCreate: true, passwordEnabled: true);

        var result = await ResolveAsync(host, Identity("subject-1", "first.person"));

        Assert.Null(result.User);
        Assert.Equal(OidcRefusal.SetupRequired, result.Refusal);
        Assert.Equal("oidc_setup_required", OidcSetup.ErrorCodeFor(OidcRefusal.SetupRequired));
        await host.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<User>().AnyAsync());
            Assert.False(await db.Set<Setting>().AnyAsync(s => s.Key == SettingKeys.SetupComplete));
        });
    }

    [Fact]
    public async Task With_password_sign_in_on_oidc_follows_the_normal_rules_once_setup_is_done()
    {
        await using var host = OidcHost(autoCreate: true, passwordEnabled: true);
        await SetUpAdminAsync(NewClient(host));

        var result = await ResolveAsync(host, Identity("subject-1", "second.person"));

        Assert.NotNull(result.User);
        Assert.False(result.User.IsAdmin);
    }

    [Fact]
    public async Task With_password_sign_in_off_the_first_oidc_sign_in_becomes_the_admin_even_with_auto_create_off()
    {
        await using var host = OidcHost(autoCreate: false, passwordEnabled: false);

        var result = await ResolveAsync(host, Identity("subject-1", "first.person"));

        Assert.NotNull(result.User);
        Assert.True(result.User.IsAdmin);
        Assert.Equal("first.person", result.User.Username);
        await host.WithDbAsync(async db => Assert.True(await db.Set<Setting>().AnyAsync(s => s.Key == SettingKeys.SetupComplete)));
    }

    [Fact]
    public async Task A_known_identity_signs_in_as_the_same_user()
    {
        await using var host = OidcHost();
        var first = await ResolveAsync(host, Identity("subject-1"));
        var again = await ResolveAsync(host, Identity("subject-1"));
        Assert.Equal(first.User!.Id, again.User!.Id);
    }

    [Fact]
    public async Task An_unknown_identity_is_refused_and_no_account_is_created_when_auto_create_is_off()
    {
        await using var host = OidcHost(autoCreate: false);
        await ResolveAsync(host, Identity("subject-1"));

        var result = await ResolveAsync(host, Identity("subject-2"));

        Assert.Null(result.User);
        Assert.Equal(OidcRefusal.NoAccount, result.Refusal);
        await host.WithDbAsync(async db => Assert.Equal(1, await db.Set<User>().CountAsync()));
    }

    [Fact]
    public async Task An_unknown_identity_gets_a_non_admin_account_when_auto_create_is_on()
    {
        await using var host = OidcHost(autoCreate: true);
        await ResolveAsync(host, Identity("subject-1"));

        var result = await ResolveAsync(host, Identity("subject-2", "second.person"));

        Assert.NotNull(result.User);
        Assert.False(result.User.IsAdmin);
        Assert.Equal((Issuer, "subject-2"), (result.User.OidcIssuer, result.User.OidcSubject));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_identity_is_never_matched_to_an_existing_user_by_username(bool autoCreate)
    {
        await using var host = OidcHost(autoCreate, passwordEnabled: true);
        await SetUpAdminAsync(NewClient(host)); // a password user called admin.one

        var result = await ResolveAsync(host, Identity("subject-9", preferredUsername: AdminUsername));

        if (autoCreate)
        {
            Assert.NotNull(result.User);
            Assert.False(result.User.IsAdmin);
            Assert.NotEqual(AdminUsername, result.User.Username);
        }
        else
        {
            Assert.Equal(OidcRefusal.NoAccount, result.Refusal);
        }
        await host.WithDbAsync(async db =>
        {
            var passwordAdmin = await db.Set<User>().SingleAsync(u => u.NormalisedUsername == "ADMIN.ONE");
            Assert.Null(passwordAdmin.OidcSubject);
        });
    }

    [Fact]
    public async Task An_identity_from_any_issuer_but_the_configured_one_is_refused_even_with_a_known_subject()
    {
        await using var host = OidcHost(autoCreate: false);
        await ResolveAsync(host, Identity("subject-1"));

        var result = await ResolveAsync(host, Identity("subject-1", issuer: "https://other.example.test"));

        Assert.Equal(OidcRefusal.Failed, result.Refusal);
    }

    [Fact]
    public async Task A_disabled_oidc_user_is_refused()
    {
        await using var host = OidcHost(autoCreate: true);
        await ResolveAsync(host, Identity("subject-1"));
        var member = await ResolveAsync(host, Identity("subject-2"));
        await host.WithDbAsync(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.Id == member.User!.Id);
            user.IsDisabled = true;
            await db.SaveChangesAsync();
        });

        var result = await ResolveAsync(host, Identity("subject-2"));

        Assert.Equal(OidcRefusal.Disabled, result.Refusal);
    }
}
