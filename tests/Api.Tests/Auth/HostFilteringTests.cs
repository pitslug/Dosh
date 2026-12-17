using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Host filtering for the Windows app (docs/SPEC.md 4.34 "The server's environment"): with
/// <c>AllowedHosts=127.0.0.1;localhost</c>, a page that reaches the port under another name (DNS rebinding) is refused,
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
        _host = new() { Settings = { ["AllowedHosts"] = "127.0.0.1;localhost" } };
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

    private Task<HttpResponseMessage> GetAsync(string baseAddress, string? forwardedHost = null)
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(baseAddress) });
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);
        return client.SendAsync(request);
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

    [Theory]
    [InlineData("http://127.0.0.1:47815")]
    [InlineData("http://localhost:47815")]
    public async Task The_loopback_address_and_localhost_on_the_apps_port_are_served(string baseAddress)
    {
        var response = await GetAsync(baseAddress);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>Host filtering under the default <c>TRUSTED_PROXIES</c>, which believes loopback.</summary>
public sealed class HostFilteringDefaultProxiesTests() : HostFilteringTests(null);

/// <summary>Host filtering under <c>TRUSTED_PROXIES=none</c>, as the Windows app starts the server (docs/SPEC.md 4.34).</summary>
public sealed class HostFilteringNoProxiesTests() : HostFilteringTests("none");
