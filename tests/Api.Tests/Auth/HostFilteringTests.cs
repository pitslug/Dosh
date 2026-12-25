using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Host filtering for the Windows app (docs/SPEC.md 4.34 "The server's environment"): with <c>AllowedHosts=127.0.0.1</c>,
/// a page that reaches the port under another name (DNS rebinding) is refused, and <c>localhost</c> (a bookmark or a single
/// sign-on return address from before) is sent on to <c>127.0.0.1</c> on the same port for a GET or HEAD,
/// even when it sends <c>X-Forwarded-Host</c> naming an allowed host from a trusted address, because host filtering runs
/// before the forwarded headers are read. Run under the default <c>TRUSTED_PROXIES</c> (loopback trusted, so the header
/// would be believed if it were read first) and under <c>none</c>, the Windows app's setting.
/// </summary>
public abstract class HostFilteringTests : IDisposable
{
    private readonly TestHost _host;
    private readonly WebApplicationFactory<Program> _app;

    protected HostFilteringTests(string? trustedProxies)
    {
        _host = new() { Settings = { ["AllowedHosts"] = "127.0.0.1", ["INSTALL_KIND"] = "windows" } };
        if (trustedProxies is not null) _host.Settings["TRUSTED_PROXIES"] = trustedProxies;
        // Every request arrives from 127.0.0.1: set before anything else runs.
        _app = _host.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Insert(0, ServiceDescriptor.Transient<IStartupFilter, FromLoopback>())));
    }

    public void Dispose()
    {
        _app.Dispose();
        _host.Dispose();
    }

    private sealed class FromLoopback : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private Task<HttpResponseMessage> GetAsync(string baseAddress, string? forwardedHost = null, string path = "/api/health",
        HttpMethod? method = null, bool serviceWorker = false)
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(baseAddress), AllowAutoRedirect = false });
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);
        if (serviceWorker) request.Headers.Add("Service-Worker", "script");
        return client.SendAsync(request);
    }

    [Fact]
    public async Task A_service_workers_script_is_answered_only_under_the_allowed_name()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("http://127.0.0.1:47815", path: "/sw.js", serviceWorker: true)).StatusCode);

        var refused = await GetAsync("http://evil.example", path: "/sw.js", serviceWorker: true);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.False(refused.Headers.Contains("Clear-Site-Data"));
    }

    [Fact]
    public async Task Another_host_name_is_refused()
    {
        var response = await GetAsync("http://evil.example");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Another_host_name_is_refused_even_with_a_forwarded_host_naming_an_allowed_one_from_a_trusted_address()
    {
        var response = await GetAsync("http://evil.example", forwardedHost: "localhost");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_loopback_address_on_the_apps_port_is_served()
    {
        var response = await GetAsync("http://127.0.0.1:47815");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Localhost_is_sent_on_to_the_loopback_address_with_the_same_port_path_and_query(string method)
    {
        var response = await GetAsync("http://LocalHost:47815", path: "/b/x/accounts?from=2026-12-01&a=%20b", method: new HttpMethod(method));

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("http://127.0.0.1:47815/b/x/accounts?from=2026-12-01&a=%20b", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Localhost_for_anything_but_a_read_is_still_refused()
    {
        var response = await GetAsync("http://localhost:47815", path: "/api/auth/login", method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_name_that_only_starts_with_localhost_is_refused()
    {
        var response = await GetAsync("http://localhost.evil.example:47815");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

/// <summary>Host filtering under the default <c>TRUSTED_PROXIES</c>, which believes loopback.</summary>
public sealed class HostFilteringDefaultProxiesTests() : HostFilteringTests(null);

/// <summary>Host filtering under <c>TRUSTED_PROXIES=none</c>, as the Windows app starts the server (docs/SPEC.md 4.34).</summary>
public sealed class HostFilteringNoProxiesTests() : HostFilteringTests("none");

/// <summary>
/// A server (not the Windows app) never sends localhost on: host filtering alone answers. It is open by default, and a person may
/// close it with the <c>AllowedHosts</c> variable (docs/SPEC.md 4.1d "Host names"): their public name, and <c>localhost</c>, which the
/// image's own health check asks for.
/// </summary>
public sealed class HostFilteringOnAServerTests
{
    private const string Public = "budget.example.org";

    /// <summary>What the image's HEALTHCHECK asks (Dockerfile): kept the same as it, or the tests below prove nothing.</summary>
    private const string HealthCheck = "http://localhost:8080/api/health";

    private static async Task<HttpStatusCode> AskAsync(string? allowed, string address, string? forwardedHost = null)
    {
        await using var host = new TestHost();
        if (allowed is not null) host.Settings["AllowedHosts"] = allowed;
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);
        return (await client.SendAsync(request)).StatusCode;
    }

    [Fact]
    public void The_images_health_check_asks_for_localhost()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.Contains("curl -fsS " + HealthCheck, File.ReadAllText(Path.Combine(dir!.FullName, "Dockerfile")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Left_alone_a_server_answers_under_any_name()
    {
        Assert.Equal(HttpStatusCode.OK, await AskAsync(null, $"https://{Public}/api/health"));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(null, HealthCheck));
    }

    [Theory]
    [InlineData($"https://{Public}/api/health", HttpStatusCode.OK)]
    [InlineData($"https://{Public}:8443/api/health", HttpStatusCode.OK)]
    [InlineData(HealthCheck, HttpStatusCode.OK)]
    [InlineData("https://evil.example/api/health", HttpStatusCode.BadRequest)]
    [InlineData($"https://{Public}.evil.example/api/health", HttpStatusCode.BadRequest)]
    [InlineData("http://192.0.2.10:8080/api/health", HttpStatusCode.BadRequest)]
    public async Task With_the_public_name_and_localhost_allowed_only_those_are_answered(string address, HttpStatusCode expected)
    {
        Assert.Equal(expected, await AskAsync($"{Public};localhost", address));
    }

    [Fact]
    public async Task The_public_name_alone_stops_the_images_health_check()
    {
        Assert.Equal(HttpStatusCode.OK, await AskAsync(Public, $"https://{Public}/api/health"));
        Assert.Equal(HttpStatusCode.BadRequest, await AskAsync(Public, HealthCheck));
    }

    [Fact]
    public async Task A_proxy_that_sends_a_host_of_its_own_is_judged_on_that_not_on_the_name_it_forwards()
    {
        Assert.Equal(HttpStatusCode.BadRequest, await AskAsync($"{Public};localhost", "http://app:8080/api/health", forwardedHost: Public));
        Assert.Equal(HttpStatusCode.OK, await AskAsync($"{Public};localhost;app", "http://app:8080/api/health", forwardedHost: Public));
    }

    [Fact]
    public async Task Localhost_is_refused_when_it_is_not_an_allowed_host()
    {
        await using var host = new TestHost { Settings = { ["AllowedHosts"] = "127.0.0.1" } };
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost:47815"), AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
