using System.Net;
using System.Net.Sockets;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Whether the key address, built from the address the admin opened Settings through, could be reached by openfeed
/// (docs/SPEC.md 4.17, the admin GET's <c>addressWarning</c>); when it could not, the words point to pasting the key instead. A hint, not a guarantee: a name with a dot passes even if it only resolves inside a home network
/// (<c>.lan</c>, <c>.internal</c>), and the host comes from the client. The words never echo the host.
/// </summary>
public static class PublicAddress
{
    public const string NotHttpsWords =
        "This key address is not HTTPS, so openfeed cannot use it. Open Settings through your public HTTPS address, or paste the public key into openfeed instead.";

    public const string NotPublicWords =
        "This key address is not public, so openfeed cannot reach it. Open Settings through your public address, or paste the public key into openfeed instead.";

    /// <summary>
    /// True for the unspecified addresses (0.0.0.0, ::), loopback (127/8, ::1), the private ranges (10/8, 172.16/12, 192.168/16, fc00::/7), link-local (169.254/16,
    /// fe80::/10) and shared address space (100.64/10), and for the IPv4-mapped IPv6 form of each IPv4 range.
    /// </summary>
    public static bool IsPrivateOrLoopback(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
        var b = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork =>
                b[0] == 10
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && (b[1] & 0xC0) == 64),
            AddressFamily.InterNetworkV6 => (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80),
            _ => false,
        };
    }

    /// <summary>
    /// The warning for the key address built from this request, or null. A host that is a loopback or private address, or a
    /// name with no dot (<c>localhost</c>, a bare machine name), is "not public"; otherwise a request that is not
    /// HTTPS (after forwarded headers, as <c>OidcSetup.NeedsHttps</c> judges it) is "not HTTPS". When both hold, the first.
    /// </summary>
    public static string? WarningFor(HttpRequest request)
    {
        if (!LooksPublic(request.Host.Host)) return NotPublicWords;
        return request.IsHttps ? null : NotHttpsWords;
    }

    /// <summary>False for a loopback or private address and for a name with no dot.</summary>
    internal static bool LooksPublic(string host)
    {
        host = host.Trim('[', ']');
        if (IPAddress.TryParse(host, out var address)) return !IsPrivateOrLoopback(address);
        return host.Trim('.').Contains('.');
    }
}
