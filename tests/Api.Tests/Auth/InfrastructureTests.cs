using System.Net;
using System.Text;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Forwarded headers from trusted proxies only, and data-protection keys kept under DATA_DIR.</summary>
public class InfrastructureTests
{
    /// <summary>Posts first-run setup as if from <paramref name="remoteAddress"/>, claiming the original request was HTTPS.</summary>
    private static async Task<string> SetupCookieViaProxy(TestHost host, string remoteAddress)
    {
        var body = Encoding.UTF8.GetBytes("""{ "username": "first", "displayName": "First", "password": "a-long-enough-password" }""");
        var context = await host.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
            c.Request.Method = HttpMethods.Post;
            c.Request.Path = "/api/auth/setup";
            c.Request.Headers["X-Requested-With"] = "fetch";
            c.Request.Headers["X-Forwarded-Proto"] = "https";
            c.Request.Headers["X-Forwarded-For"] = "198.51.100.7";
            c.Request.ContentType = "application/json";
            c.Request.ContentLength = body.Length;
            c.Request.Body = new MemoryStream(body);
            c.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        });
        Assert.Equal(StatusCodes.Status204NoContent, context.Response.StatusCode);
        return context.Response.Headers.SetCookie.Single(c => c!.StartsWith(CookieSetup.CookieName + "="))!;
    }

    /// <summary>A hand-built test request says it has no body unless told otherwise.</summary>
    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("192.168.50.20")]
    [InlineData("127.0.0.1")]
    public async Task Forwarded_https_from_a_default_trusted_proxy_makes_the_cookie_secure(string proxy)
    {
        await using var host = NewHost();
        Assert.Contains("secure", await SetupCookieViaProxy(host, proxy), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Forwarded_headers_from_an_untrusted_address_are_ignored()
    {
        await using var host = NewHost();
        Assert.DoesNotContain("secure", await SetupCookieViaProxy(host, "203.0.113.50"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TRUSTED_PROXIES_replaces_the_default_list()
    {
        await using var host = NewHost(("TRUSTED_PROXIES", "192.0.2.10, 198.18.0.0/15"));
        Assert.DoesNotContain("secure", await SetupCookieViaProxy(host, "10.1.2.3"), StringComparison.OrdinalIgnoreCase);

        await using var other = NewHost(("TRUSTED_PROXIES", "192.0.2.10, 198.18.0.0/15"));
        Assert.Contains("secure", await SetupCookieViaProxy(other, "198.19.4.5"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_malformed_TRUSTED_PROXIES_entry_or_a_value_with_no_entries_is_rejected()
    {
        Assert.Throws<TrustedProxiesException>(() => ForwardedHeadersSetup.ParseTrustedProxies("10.0.0.0/8, not-an-address"));
        Assert.Throws<TrustedProxiesException>(() => ForwardedHeadersSetup.ParseTrustedProxies(" , "));
    }

    /// <summary>
    /// "172.18.0.5/16" is how a container's own address is often printed. .NET 10 reads it as the whole 172.18.0.0/16, and
    /// "10/8" as 0.0.0.0/8; either would trust addresses nobody named, so start-up stops as it did before.
    /// </summary>
    [Theory]
    [InlineData("172.18.0.5/16")]
    [InlineData("192.168.1.20/24")]
    [InlineData("fd00::5/64")]
    [InlineData("::ffff:10.0.0.5/104")]
    [InlineData("10/8")]
    [InlineData("10.0.0.0/33")]
    public void A_range_whose_address_is_not_its_first_is_rejected(string entry) =>
        Assert.Throws<TrustedProxiesException>(() => ForwardedHeadersSetup.ParseTrustedProxies(entry));

    [Theory]
    [InlineData("172.18.0.0/16", "172.18.0.0/16")]
    [InlineData("fd00::/64", "fd00::/64")]
    [InlineData("172.18.0.5", "172.18.0.5/32")]
    [InlineData("::ffff:10.0.0.0/104", "10.0.0.0/8")]
    [InlineData("::ffff:10.0.0.5", "10.0.0.5/32")]
    [InlineData("::/0", "::/0,0.0.0.0/0")]
    public void A_range_is_read_as_written_with_mapped_addresses_as_ipv4(string entry, string read) =>
        Assert.Equal(read, string.Join(",", ForwardedHeadersSetup.ParseTrustedProxies(entry)));

    [Fact]
    public async Task Keys_kept_in_DATA_DIR_let_a_restarted_app_read_what_the_previous_one_protected()
    {
        var dataDir = Directory.CreateTempSubdirectory("auth-tests-").FullName;
        try
        {
            string protectedText;
            await using (var first = NewHost(("DATA_DIR", dataDir)))
                protectedText = first.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("a session");

            Assert.NotEmpty(Directory.GetFiles(Path.Combine(dataDir, "keys"), "*.xml"));

            await using var second = NewHost(("DATA_DIR", dataDir));
            Assert.Equal("a session", second.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(protectedText));
        }
        finally
        {
            Directory.Delete(dataDir, recursive: true);
        }
    }

    [Fact]
    public async Task A_missing_DATA_DIR_falls_back_to_the_default_key_ring_and_sign_in_still_works()
    {
        var missing = Path.Combine(Path.GetTempPath(), "auth-tests-missing-" + Guid.NewGuid().ToString("N"));
        await using var host = NewHost(("DATA_DIR", missing));
        var client = NewClient(host);
        await SetUpAdminAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.False(Directory.Exists(missing));
    }
}
