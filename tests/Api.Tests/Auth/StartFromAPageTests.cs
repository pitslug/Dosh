using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Another site can load a start of single sign-on in a hidden picture, and each load leaves cookies behind until the
/// browser's requests are too large to answer. So a start answers only the browser itself opening it (docs/SPEC.md 4.1d).
/// </summary>
public class StartFromAPageTests
{
    private const string SignIn = "/api/auth/oidc/start?returnUrl=/budget";
    private const string Phone = "/api/auth/oidc/start?app=q3Yp8Zk1vR5tN7wXc2Lb9Hd4Jf6Gs0Ma-Ue_IoTyBxE";
    private const string Reauth = "/api/auth/oidc/reauth/start?returnUrl=/settings";

    private static async Task<(AuthApp App, HttpClient Admin)> StartAsync()
    {
        var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await app.LinkAsync(admin, AuthApp.AdminPassword, "start-subject", "/settings");
        return (app, admin);
    }

    private static Task<HttpResponseMessage> Load(HttpClient browser, string path, params string[] destination)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (destination.Length > 0) request.Headers.Add("Sec-Fetch-Dest", destination);
        return browser.SendAsync(request);
    }

    [Theory]
    [InlineData("image")]
    [InlineData("iframe")]
    [InlineData("empty")]
    [InlineData("script")]
    [InlineData("document", "image")]
    public async Task A_start_loaded_by_a_page_is_refused_and_leaves_no_cookie(params string[] destination)
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var asked = app.Stub.Requests.Count;

        foreach (var path in new[] { SignIn, Phone, Reauth })
        {
            var refused = await Load(admin, path, destination);

            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.False(refused.Headers.Contains("Set-Cookie"), path);
            Assert.Null(refused.Headers.Location);
            Assert.Equal("Open single sign-on from its button, not from inside another page.", (string?)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["detail"]);
        }
        Assert.Equal(asked, app.Stub.Requests.Count);
    }

    [Theory]
    [InlineData]
    [InlineData("document")]
    public async Task The_browser_opening_a_start_and_one_that_says_nothing_both_go_to_the_provider(params string[] destination)
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        foreach (var (browser, path) in new[] { (app.Client(), SignIn), (app.Client(), Phone), (admin, Reauth) })
        {
            var started = await Load(browser, path, destination);

            Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
            Assert.StartsWith(StubProvider.Issuer + "/authorize", started.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_starts_the_web_client_asks_for_with_a_request_of_its_own_are_left_alone()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (_, token) = await InviteKit.CreateInviteAsync(admin);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/invites/oidc/start") { Content = JsonContent.Create(new { token, username = "new.person" }) };
        request.Headers.Add("Sec-Fetch-Dest", "empty");

        Assert.Equal(HttpStatusCode.OK, (await app.Client().SendAsync(request)).StatusCode);
    }
}
