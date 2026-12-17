using System.Net;
using System.Text;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// <c>TRUSTED_PROXIES=none</c> (docs/SPEC.md 4.34 and 6): no forwarded header is believed from anyone, loopback included.
/// The Windows app is reached only directly, so trusting loopback would let any program on the PC choose its own address.
/// </summary>
public class TrustedProxiesNoneTests
{
    private static Task<HttpContext> SendAsync(TestHost host, string path, string method, string? json,
        string remote, params (string Name, string Value)[] headers) =>
        host.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            c.Request.Method = method;
            c.Request.Path = path;
            foreach (var (name, value) in headers) c.Request.Headers[name] = value;
            if (json is null) return;
            var body = Encoding.UTF8.GetBytes(json);
            c.Request.Headers["X-Requested-With"] = "fetch";
            c.Request.ContentType = "application/json";
            c.Request.ContentLength = body.Length;
            c.Request.Body = new MemoryStream(body);
            c.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        });

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    /// <summary>
    /// A sign-in attempt from 127.0.0.1 with a username past the length limit, so it counts against the address alone and
    /// costs no hashing; each claims a different forwarded client.
    /// </summary>
    private static async Task<int> AttemptAsync(TestHost host, int i)
    {
        var name = new string('x', UsernameRules.MaxLength + 1) + i;
        var context = await SendAsync(host, "/api/auth/login", HttpMethods.Post, $$"""{ "username": "{{name}}", "password": "wrong-password-here" }""",
            "127.0.0.1", ("X-Forwarded-For", $"203.0.113.{i + 1}"));
        return context.Response.StatusCode;
    }

    [Theory]
    [InlineData("none")]
    [InlineData(" NONE ")]
    public async Task With_none_the_sign_in_throttle_counts_a_loopback_client_as_loopback_whatever_address_it_forwards(string setting)
    {
        await using var host = NewHost(("TRUSTED_PROXIES", setting));

        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress; i++)
            Assert.Equal(StatusCodes.Status401Unauthorized, await AttemptAsync(host, i));

        Assert.Equal(StatusCodes.Status429TooManyRequests, await AttemptAsync(host, LoginThrottle.MaxFailuresPerAddress));
    }

    [Fact]
    public async Task By_contrast_the_default_believes_a_loopback_proxy_so_each_forwarded_address_has_its_own_count()
    {
        await using var host = NewHost();

        for (var i = 0; i <= LoginThrottle.MaxFailuresPerAddress; i++)
            Assert.Equal(StatusCodes.Status401Unauthorized, await AttemptAsync(host, i));
    }

    [Fact]
    public async Task With_none_forwarded_https_from_loopback_does_not_make_the_session_cookie_secure()
    {
        await using var host = NewHost(("TRUSTED_PROXIES", "none"));

        var context = await SendAsync(host, "/api/auth/setup", HttpMethods.Post,
            """{ "username": "first", "displayName": "First", "password": "a-long-enough-password" }""",
            "127.0.0.1", ("X-Forwarded-Proto", "https"), ("X-Forwarded-For", "198.51.100.7"));

        Assert.Equal(StatusCodes.Status204NoContent, context.Response.StatusCode);
        Assert.False(context.Request.IsHttps);
        var cookie = context.Response.Headers.SetCookie.Single(c => c!.StartsWith(CookieSetup.CookieName + "=", StringComparison.Ordinal))!;
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task With_none_forwarded_host_and_for_from_loopback_are_ignored()
    {
        await using var host = NewHost(("TRUSTED_PROXIES", "none"));

        var context = await SendAsync(host, "/api/health", HttpMethods.Get, null, "127.0.0.1",
            ("X-Forwarded-For", "203.0.113.9"), ("X-Forwarded-Proto", "https"), ("X-Forwarded-Host", "forged-host.example"));

        Assert.Equal("127.0.0.1", context.Connection.RemoteIpAddress!.ToString());
        Assert.Equal("http", context.Request.Scheme);
        Assert.NotEqual("forged-host.example", context.Request.Host.Host);
    }
}
