using System.Net;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// The single sign-on handler answers some addresses itself, before any endpoint (docs/SPEC.md 4.1d "The handler's own addresses").
/// A page anywhere can send a browser to one, so none of them may end a session.
/// </summary>
public class RemoteSignOutTests
{
    private static FormUrlEncodedContent Form() => new([new("sid", "any")]);

    [Fact]
    public async Task The_frameworks_remote_sign_out_address_is_as_unknown_as_any_other_and_signs_nobody_out()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        foreach (var query in new[] { "", "?iss=" + Uri.EscapeDataString(StubProvider.Issuer) + "&sid=any" })
        {
            var (known, unknown) = (await admin.GetAsync("/signout-oidc" + query), await admin.GetAsync("/no-such-address" + query));
            Assert.Equal((unknown.StatusCode, unknown.Content.Headers.ContentType), (known.StatusCode, known.Content.Headers.ContentType));
            Assert.False(known.Headers.Contains("Set-Cookie"));
        }
        Assert.Equal((await admin.PostAsync("/no-such-address", Form())).StatusCode, (await admin.PostAsync("/signout-oidc", Form())).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task The_address_a_provider_returns_to_after_a_sign_out_signs_nobody_out()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        await admin.GetAsync("/signout-callback-oidc?state=anything");
        await admin.PostAsync("/signout-callback-oidc", Form());

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
    }
}
