using System.Net;
using Budgeting.Api.BankFeed;
using Microsoft.AspNetCore.Http;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Which addresses openfeed could never reach (docs/SPEC.md 4.17, admin GET's <c>addressWarning</c>): loopback, the private
/// ranges, link-local and shared address space, in IPv4, IPv6 and IPv4-mapped IPv6 forms. Judged by one pure function.
/// </summary>
public class PublicAddressTests
{
    [Theory]
    // Loopback
    [InlineData("127.0.0.1", true)]
    [InlineData("127.255.255.254", true)]
    [InlineData("::1", true)]
    // 10/8
    [InlineData("10.0.0.0", true)]
    [InlineData("10.255.255.255", true)]
    [InlineData("9.255.255.255", false)]
    [InlineData("11.0.0.0", false)]
    // 172.16/12
    [InlineData("172.16.0.0", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.15.255.255", false)]
    [InlineData("172.32.0.0", false)]
    // 192.168/16
    [InlineData("192.168.0.1", true)]
    [InlineData("192.168.255.255", true)]
    [InlineData("192.167.255.255", false)]
    [InlineData("192.169.0.0", false)]
    // 169.254/16
    [InlineData("169.254.0.0", true)]
    [InlineData("169.254.255.255", true)]
    [InlineData("169.253.255.255", false)]
    [InlineData("169.255.0.0", false)]
    // 100.64/10
    [InlineData("100.64.0.0", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.0", false)]
    // fc00::/7
    [InlineData("fc00::", true)]
    [InlineData("fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", true)]
    [InlineData("fbff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", false)]
    [InlineData("fe00::", false)]
    // fe80::/10
    [InlineData("fe80::", true)]
    [InlineData("febf:ffff:ffff:ffff:ffff:ffff:ffff:ffff", true)]
    [InlineData("fe7f:ffff:ffff:ffff:ffff:ffff:ffff:ffff", false)]
    [InlineData("fec0::", false)]
    // IPv4-mapped forms
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("::ffff:10.1.2.3", true)]
    [InlineData("::ffff:172.20.0.1", true)]
    [InlineData("::ffff:192.168.1.1", true)]
    [InlineData("::ffff:169.254.1.1", true)]
    [InlineData("::ffff:100.100.0.1", true)]
    [InlineData("::ffff:203.0.113.10", false)]
    // The unspecified addresses
    [InlineData("0.0.0.0", true)]
    [InlineData("::", true)]
    [InlineData("::ffff:0.0.0.0", true)]
    [InlineData("0.0.0.1", false)]
    // Public
    [InlineData("203.0.113.10", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2606:4700::1111", false)]
    public void An_address_is_private_or_loopback_only_inside_the_listed_ranges(string address, bool expected) =>
        Assert.Equal(expected, PublicAddress.IsPrivateOrLoopback(IPAddress.Parse(address)));
    private const string NotHttps = "This key address is not HTTPS, so openfeed cannot use it. Open Settings through your public HTTPS address, or paste the public key into openfeed instead.";
    private const string NotPublic = "This key address is not public, so openfeed cannot reach it. Open Settings through your public address, or paste the public key into openfeed instead.";

    [Theory]
    [InlineData("https", "budget.example.net", null)]
    [InlineData("http", "budget.example.net", NotHttps)]
    [InlineData("https", "localhost", NotPublic)]
    [InlineData("https", "budget", NotPublic)]
    [InlineData("https", "budget.", NotPublic)]
    [InlineData("https", "192.168.1.20", NotPublic)]
    [InlineData("https", "[fd00::1]", NotPublic)]
    [InlineData("https", "0.0.0.0", NotPublic)]
    [InlineData("https", "[::]", NotPublic)]
    [InlineData("https", "203.0.113.10", null)]
    [InlineData("https", "[2001:db8::1]", null)]
    [InlineData("http", "10.0.0.5", NotPublic)] // both hold: "not public" wins
    [InlineData("http", "localhost:5080", NotPublic)]
    [InlineData("https", "budget.example.net:8443", null)]
    public void The_address_warning_judges_the_host_then_the_scheme_and_never_echoes_the_host(string scheme, string host, string? expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = scheme;
        http.Request.Host = new HostString(host);

        var warning = PublicAddress.WarningFor(http.Request);

        Assert.Equal(expected, warning);
        if (warning is not null) Assert.DoesNotContain(new HostString(host).Host.Trim('[', ']'), warning);
    }
}
