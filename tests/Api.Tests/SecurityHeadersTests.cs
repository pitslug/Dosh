using System.Net;
using System.Text;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Hosting;

namespace Budgeting.Api.Tests;

/// <summary>
/// The headers every answer carries (docs/SPEC.md 4.17, <c>SecurityHeadersFeature</c>): the page cannot be framed, nothing
/// it loads comes from another site, the browser never guesses a type, no address leaks to another site in a referrer, and
/// nothing under <c>/api</c> is kept by a browser or a proxy. An endpoint that sets a stricter policy of its own (the sign-in
/// icon) or its own caching keeps it.
/// </summary>
public sealed class SecurityHeadersTests : IDisposable
{
    private const string Policy = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "security-headers-" + Guid.NewGuid().ToString("N"));

    public SecurityHeadersTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!DOCTYPE html><html><body>web client</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-B4x9Qz1a.js"), "console.log(1);");
    }

    public void Dispose()
    {
        try { Directory.Delete(_webRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private TestHost Host()
    {
        var host = new TestHost();
        host.Settings[WebHostDefaults.WebRootKey] = _webRoot;
        return host;
    }

    private static string? One(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? string.Join(", ", values) : null;

    private static void AssertEveryAnswerHeader(HttpResponseMessage response, string? policy = Policy)
    {
        Assert.Equal(policy, One(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", One(response, "X-Content-Type-Options"));
        Assert.Equal("same-origin", One(response, "Referrer-Policy"));
        Assert.Equal("DENY", One(response, "X-Frame-Options"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/budget")]
    [InlineData("/assets/index-B4x9Qz1a.js")]
    public async Task The_web_client_and_its_files_carry_every_header_and_keep_their_own_caching(string path)
    {
        using var host = Host();
        using var response = await host.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertEveryAnswerHeader(response);
        Assert.NotEqual("no-store", response.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("/api/auth/config", HttpStatusCode.OK)]
    [InlineData("/api/no-such-thing", HttpStatusCode.NotFound)]
    [InlineData("/api/budgets/00000000-0000-0000-0000-00000000abcd/accounts", HttpStatusCode.NotFound)]
    public async Task Every_api_answer_carries_every_header_and_is_never_stored(string path, HttpStatusCode status)
    {
        using var host = Host();
        using var response = await host.CreateClient().GetAsync(path);

        Assert.Equal(status, response.StatusCode);
        AssertEveryAnswerHeader(response);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task A_refusal_written_before_any_endpoint_runs_carries_them_too()
    {
        using var host = Host();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        using var response = await client.PostAsync("/api/auth/logout", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // no X-Requested-With
        Assert.Contains("X-Requested-With", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        AssertEveryAnswerHeader(response);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task The_sign_in_icon_keeps_its_own_stricter_policy()
    {
        using var host = Host();
        using var response = await host.CreateClient().GetAsync("/api/auth/oidc/icon");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertEveryAnswerHeader(response, SignInIconEndpoints.ContentSecurityPolicy);
    }

    [Fact]
    public async Task A_route_outside_api_carries_them_too()
    {
        using var host = Host();
        using var response = await host.CreateClient().GetAsync("/.well-known/jwks.json");

        AssertEveryAnswerHeader(response);
    }
}
