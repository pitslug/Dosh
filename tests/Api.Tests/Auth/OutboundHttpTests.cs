using System.Net;
using System.Net.Sockets;
using System.Text;
using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The rules for requests the server makes to an identity provider, tested against real sockets where possible.</summary>
public class OutboundHttpTests
{
    [Theory]
    [InlineData("10.0.0.5", true)]
    [InlineData("192.168.50.2", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("203.0.113.10", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("169.254.10.1", false)]
    [InlineData("100.100.100.200", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00:ec2::254", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("64:ff9b::a9fe:a9fe", false)]   // NAT64 of 169.254.169.254
    [InlineData("64:ff9b::a00:5", true)]        // NAT64 of 10.0.0.5
    [InlineData("::a9fe:a9fe", false)]          // IPv4-compatible 169.254.169.254
    [InlineData("::6464:64c8", false)]          // IPv4-compatible 100.100.100.200
    [InlineData("::a00:5", true)]               // IPv4-compatible 10.0.0.5
    [InlineData("2002:a9fe:a9fe::1", false)]    // 6to4 of 169.254.169.254
    [InlineData("2002:a00:5::1", true)]         // 6to4 of 10.0.0.5
    [InlineData("::ffff:10.0.0.5", true)]
    [InlineData("fec0::1", false)]              // site-local
    [InlineData("fd12:3456::1", true)]
    [InlineData("::1", true)]
    public void Private_addresses_are_allowed_and_link_local_metadata_and_unspecified_ones_are_not(string address, bool allowed)
    {
        Assert.Equal(allowed, OutboundHttp.IsAllowedAddress(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("https://id.example.test", true)]
    [InlineData("https://id.example.test/realms/home", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://127.0.0.1:9000", true)]
    [InlineData("http://id.example.test", false)]
    [InlineData("http://10.0.0.5", false)]
    [InlineData("https://user:pw@id.example.test", false)]
    [InlineData("https://id.example.test/#x", false)]
    [InlineData("/relative", false)]
    public void The_issuer_must_be_https_or_loopback_http(string issuer, bool valid)
    {
        Assert.Equal(valid, OutboundHttp.ValidateIssuer(issuer) is null);
    }

    [Theory]
    [InlineData("https://169.254.169.254/")]
    [InlineData("https://0.0.0.0/")]
    [InlineData("https://[fe80::1]/")]
    [InlineData("http://10.0.0.5/")]
    public async Task The_guarded_handler_refuses_to_connect_to_a_forbidden_address(string url)
    {
        using var client = new HttpClient(OutboundHttp.CreateGuardedHandler());
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));
        Assert.True(OutboundHttp.IsRefusal(ex));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://id.example.test")]
    public void Issuer_pinning_fails_closed_when_there_is_no_issuer_or_discovery_source(string? authority)
    {
        var options = new Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions { Authority = authority };
        Assert.Throws<InvalidOperationException>(() => new PinIssuerPostConfigure().PostConfigure(AuthNames.OidcScheme, options));
    }

    [Fact]
    public async Task The_probe_refuses_a_metadata_address_with_a_fixed_summary()
    {
        var result = await new OidcDiscoveryProbe(new OidcHttpHandlerFactory()).CheckAsync("https://169.254.169.254", CancellationToken.None);
        Assert.Equal(new DiscoveryCheck(false, OidcDiscoveryProbe.Refused), result);
    }

    /// <summary>A one-request-at-a-time HTTP server on loopback, answering every request with <paramref name="respond"/>.</summary>
    private static async Task<(string Issuer, Task Server)> ServeAsync(Func<string, string> respond, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var issuer = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var server = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var socket = await listener.AcceptTcpClientAsync(ct);
                    await using var stream = socket.GetStream();
                    var buffer = new byte[4096];
                    _ = await stream.ReadAsync(buffer, ct);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(respond(issuer)), ct);
                }
            }
            catch (OperationCanceledException) { }
            finally { listener.Stop(); }
        }, ct);
        await Task.Yield();
        return (issuer, server);
    }

    private static string Ok(string body) =>
        $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    private static string Discovery(string issuer, string claimed) =>
        $$"""{"issuer":"{{claimed}}","authorization_endpoint":"{{issuer}}/a","token_endpoint":"{{issuer}}/t","jwks_uri":"{{issuer}}/k","note":"{{StubProvider.Marker}}"}""";

    [Fact]
    public async Task The_probe_reaches_a_loopback_http_provider_through_the_real_handler_and_checks_its_issuer()
    {
        using var cts = new CancellationTokenSource();
        var claimed = "";
        var (issuer, server) = await ServeAsync(self => Ok(Discovery(self, claimed == "" ? self : claimed)), cts.Token);
        var probe = new OidcDiscoveryProbe(new OidcHttpHandlerFactory());

        Assert.Equal(new DiscoveryCheck(true, OidcDiscoveryProbe.Ok), await probe.CheckAsync(issuer, CancellationToken.None));
        claimed = "https://impostor.example.test";
        Assert.Equal(new DiscoveryCheck(false, OidcDiscoveryProbe.IssuerMismatch), await probe.CheckAsync(issuer, CancellationToken.None));

        cts.Cancel();
        await server;
    }

    [Fact]
    public async Task The_probe_follows_no_redirect_and_refuses_an_oversized_document()
    {
        using var cts = new CancellationTokenSource();
        var redirect = true;
        var (issuer, server) = await ServeAsync(self => redirect
            ? "HTTP/1.1 302 Found\r\nLocation: https://elsewhere.example.test/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            : Ok(Discovery(self, self).Replace("\"note\":\"", "\"note\":\"" + new string('x', OidcDiscoveryProbe.MaxBytes))), cts.Token);
        var probe = new OidcDiscoveryProbe(new OidcHttpHandlerFactory());

        Assert.Equal(new DiscoveryCheck(false, OidcDiscoveryProbe.NoDocument), await probe.CheckAsync(issuer, CancellationToken.None));
        redirect = false;
        Assert.Equal(new DiscoveryCheck(false, OidcDiscoveryProbe.NoDocument), await probe.CheckAsync(issuer, CancellationToken.None));

        cts.Cancel();
        await server;
    }

    [Fact]
    public async Task A_lone_surrogate_in_the_discovery_document_is_no_document_never_a_server_error()
    {
        using var cts = new CancellationTokenSource();
        var lone = "x" + (char)92 + "uD800y";
        var inIssuer = true;
        var (issuer, server) = await ServeAsync(self => Ok(inIssuer
            ? Discovery(self, lone)
            : Discovery(self, self).Replace("\"token_endpoint\":\"" + self + "/t\"", "\"token_endpoint\":\"" + lone + "\"", StringComparison.Ordinal)), cts.Token);
        var probe = new OidcDiscoveryProbe(new OidcHttpHandlerFactory());

        Assert.Equal(new DiscoveryCheck(false, OidcDiscoveryProbe.NoDocument), await probe.CheckAsync(issuer, CancellationToken.None));
        inIssuer = false;
        Assert.Equal(new DiscoveryCheck(false, OidcDiscoveryProbe.NoDocument), await probe.CheckAsync(issuer, CancellationToken.None));

        cts.Cancel();
        await server;
    }
}
