using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Every way of signing in is logged with who and from where (docs/SPEC.md 6.1): the user's id and the client address, never a username.</summary>
public class SignInLogTests
{
    private const string Address = "203.0.113.7";
    private const string Subject = "logged-subject";
    private const string Username = "logged.quokka";

    /// <summary>The app with every request seen as coming from <see cref="Address"/>, which TestServer itself leaves out.</summary>
    private static HttpClient At(AuthApp app) => app.Factory
        .WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new From(IPAddress.Parse(Address)))))
        .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost") });

    private sealed class From(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use((http, inner) => { http.Connection.RemoteIpAddress = address; return inner(http); });
            next(builder);
        };
    }

    private static void AssertOne(AuthApp app, string line)
    {
        Assert.Single(app.Logs.Lines, l => l.Contains(line, StringComparison.Ordinal));
        Assert.DoesNotContain("quokka", app.Logs.All, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_password_sign_in_says_who_and_from_where()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, Username, "an-invented-passphrase");

        Assert.Equal(HttpStatusCode.NoContent, (await Login(At(app), Username, "an-invented-passphrase")).StatusCode);

        AssertOne(app, $"Password sign-in succeeded {id} {Address}");
    }

    [Fact]
    public async Task A_single_sign_on_sign_in_says_who_and_from_where()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        var id = await SessionKit.AddUserAsync(app, Username, Subject);

        await app.RoundTripAsync(At(app), "/api/auth/oidc/start", Subject);

        AssertOne(app, $"Single sign-on succeeded {id} {Address}");
    }

    [Fact]
    public async Task Joining_with_single_sign_on_is_a_sign_in_too()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await InviteKit.CreateInviteAsync(admin);
        var joiner = At(app);

        await app.JoinAsync(joiner, token, Username, Subject);

        var id = (await joiner.GetFromJsonAsync<Budgeting.Api.Auth.AuthEndpoints.MeResponse>("/api/auth/me"))!.Id;
        AssertOne(app, $"Single sign-on succeeded {id} {Address}");
    }

    [Fact]
    public async Task Joining_with_a_password_is_a_sign_in_too()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await InviteKit.CreateInviteAsync(admin);
        var joiner = At(app);

        Assert.Equal(HttpStatusCode.NoContent, (await InviteKit.Accept(joiner, token, Username, "seven-crates-of-limes")).StatusCode);

        var id = (await joiner.GetFromJsonAsync<Budgeting.Api.Auth.AuthEndpoints.MeResponse>("/api/auth/me"))!.Id;
        AssertOne(app, $"Password sign-in succeeded {id} {Address}");
    }

    [Fact]
    public async Task First_set_up_is_a_sign_in_too()
    {
        await using var app = AuthApp.Start();
        var first = At(app);

        Assert.Equal(HttpStatusCode.NoContent,
            (await first.PostAsJsonAsync("/api/auth/setup", new { username = Username, displayName = "First", password = "seven-crates-of-limes" })).StatusCode);

        var id = (await first.GetFromJsonAsync<Budgeting.Api.Auth.AuthEndpoints.MeResponse>("/api/auth/me"))!.Id;
        AssertOne(app, $"Password sign-in succeeded {id} {Address}");
    }

    [Fact]
    public async Task A_link_a_proof_and_a_refused_round_trip_are_not_logged_as_sign_ins()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await app.LinkAsync(admin, AdminPassword, Subject, "/settings");
        await app.RoundTripAsync(admin, "/api/auth/oidc/reauth/start?returnUrl=/settings", Subject);
        await app.RoundTripAsync(app.Client(), "/api/auth/oidc/start", "nobody-here");

        Assert.DoesNotContain("Single sign-on succeeded", app.Logs.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_phone_apps_sign_in_says_who_and_from_where_and_only_once_it_has_its_session()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        await AuthApp.SetUpAdminAsync(app.Client());
        var id = await SessionKit.AddUserAsync(app, Username, Subject);
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var phone = At(app);
        await app.RoundTripAsync(phone, "/api/auth/oidc/start?app=" + WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), Subject);
        var value = Regex.Match(await phone.GetStringAsync("/app-sign-in"), "name=\"confirm\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;
        var confirmed = await phone.PostAsync("/app-sign-in", new FormUrlEncodedContent([new("confirm", value), new("answer", "continue")]));
        var code = confirmed.Headers.Location!.OriginalString.Split("?code=")[1];

        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsJsonAsync("/api/auth/app/session", new { code, verifier })).StatusCode);

        AssertOne(app, $"Signed in to the app {id} {Address}");
        Assert.DoesNotContain("Single sign-on succeeded", app.Logs.All, StringComparison.Ordinal);
    }
}
