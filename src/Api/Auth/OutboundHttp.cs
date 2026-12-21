using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Budgeting.Api.Auth;

/// <summary>
/// Rules for every request the server makes to an identity provider: the settings test, the discovery document,
/// the key set and the token endpoint. Addresses are checked against the address actually connected to, so a
/// name that resolves to a forbidden address is refused even if the name looked harmless.
/// </summary>
public static class OutboundHttp
{
    public const int MaxIssuerLength = 500;

    /// <summary>
    /// Returns an error message, or null when <paramref name="issuer"/> is acceptable: an absolute <c>https</c> URL,
    /// or plain <c>http</c> for a loopback host only, with no user name, query or fragment.
    /// </summary>
    public static string? ValidateIssuer(string? issuer)
    {
        const string message = "The issuer must be an https address (plain http only for this computer), with no query or fragment.";
        if (string.IsNullOrWhiteSpace(issuer) || issuer.Length > MaxIssuerLength) return message;
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri)) return message;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return message;
        if (uri.Scheme == Uri.UriSchemeHttps) return null;
        if (uri.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(uri)) return null;
        return message;
    }

    /// <summary>True for <c>http://localhost</c> or a loopback address literal.</summary>
    public static bool IsLoopbackHttp(string? issuer) =>
        Uri.TryCreate(issuer, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(uri);

    private static bool IsLoopbackHost(Uri uri) =>
        uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Private network addresses are allowed (a self-hosted provider usually lives on the same network).
    /// Refused: unspecified and "this network" addresses, link-local (which includes the common cloud metadata
    /// address 169.254.169.254), other well-known cloud metadata addresses, multicast and broadcast.
    /// </summary>
    public static bool IsAllowedAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0xfe && (b[1] & 0xc0) == 0xc0) return false;     // site-local fec0::/10 (deprecated)
            // An IPv4 address carried inside an IPv6 one is judged by the IPv4 rules.
            if (EmbeddedIPv4(address, b) is { } embedded) return IsAllowedAddress(embedded);
        }
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0) return false;                                  // 0.0.0.0/8, includes unspecified
            if (b[0] == 169 && b[1] == 254) return false;                 // link-local, includes 169.254.169.254
            if (b[0] >= 224) return false;                                // multicast, reserved, broadcast
            if (address.Equals(IPAddress.Parse("100.100.100.200"))) return false; // cloud metadata
            if (address.Equals(IPAddress.Parse("168.63.129.16"))) return false;   // cloud metadata
            return true;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None)) return false;
            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast) return false;
            if (address.Equals(IPAddress.Parse("fd00:ec2::254"))) return false; // cloud metadata
            return true;
        }
        return false;
    }

    /// <summary>
    /// The stricter rule for a service on the internet (openfeed, docs/SPEC.md 4.18): an address <see cref="IsAllowedAddress"/>
    /// takes that is also not loopback, private (10/8, 172.16/12, 192.168/16), shared (100.64/10, carrier-grade NAT) or an IPv6
    /// unique local address (fc00::/7). An IPv4 address carried inside an IPv6 one is judged by the IPv4 rules.
    /// </summary>
    public static bool IsPublicAddress(IPAddress address)
    {
        if (!IsAllowedAddress(address) || IPAddress.IsLoopback(address)) return false;
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (EmbeddedIPv4(address, b) is { } embedded) return IsPublicAddress(embedded);
            return (b[0] & 0xfe) != 0xfc;                                 // unique local fc00::/7
        }
        if (b[0] is 10 or 127) return false;                              // private, loopback
        if (b[0] == 172 && (b[1] & 0xf0) == 16) return false;            // private 172.16/12
        if (b[0] == 192 && b[1] == 168) return false;                     // private 192.168/16
        if (b[0] == 100 && (b[1] & 0xc0) == 64) return false;            // shared 100.64/10
        return true;
    }

    /// <summary>
    /// The IPv4 address inside an IPv4-mapped (<c>::ffff:a.b.c.d</c>), IPv4-compatible (<c>::a.b.c.d</c>),
    /// NAT64 (<c>64:ff9b::/96</c>) or 6to4 (<c>2002:aabb:ccdd::/48</c>) address, or null if there is none.
    /// </summary>
    private static IPAddress? EmbeddedIPv4(IPAddress address, byte[] b)
    {
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
        if (b[0] == 0x20 && b[1] == 0x02) return new IPAddress(b[2..6]);                    // 6to4
        var nat64 = b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4..12].All(x => x == 0);
        if (nat64) return new IPAddress(b[12..16]);
        var compatible = b[..12].All(x => x == 0) && !address.Equals(IPAddress.IPv6Any) && !address.Equals(IPAddress.IPv6Loopback);
        return compatible ? new IPAddress(b[12..16]) : null;
    }

    /// <summary>
    /// A handler that connects only to allowed addresses (and, for plain http, only to loopback), never follows
    /// redirects and never uses a proxy (a proxy would hide the address actually connected to).
    /// </summary>
    public static SocketsHttpHandler CreateGuardedHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = ConnectAsync,
    };

    /// <summary>
    /// The connect callback of a handler that may reach only public addresses (<see cref="IsPublicAddress"/>), the openfeed
    /// handler's (<c>BankFeedHttpHandlerFactory</c>): the same checks as the identity provider's, on a stricter rule, so plain
    /// http (loopback only) never connects at all.
    /// </summary>
    public static ValueTask<Stream> PublicOnlyConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct) =>
        ConnectAsync(context, IsPublicAddress, ct);

    private static ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct) =>
        ConnectAsync(context, IsAllowedAddress, ct);

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, Func<IPAddress, bool> allowed, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
        var plainHttp = context.InitialRequestMessage.RequestUri?.Scheme == Uri.UriSchemeHttp;
        var candidates = addresses.Where(a => allowed(a) && (!plainHttp || IPAddress.IsLoopback(a))).ToList();
        if (candidates.Count == 0) throw new OutboundRequestRefusedException();

        SocketException? lastError = null;
        foreach (var address in candidates)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                // Check what we are really connected to, not only what we asked for.
                if (socket.RemoteEndPoint is not IPEndPoint connected || !allowed(connected.Address)
                    || (plainHttp && !IPAddress.IsLoopback(connected.Address)))
                {
                    socket.Dispose();
                    throw new OutboundRequestRefusedException();
                }
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                lastError = ex;
            }
        }
        throw new HttpRequestException("The provider could not be reached.", lastError);
    }

    /// <summary>True if <paramref name="ex"/> or anything inside it is a refusal by these rules.</summary>
    public static bool IsRefusal(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is OutboundRequestRefusedException) return true;
        return false;
    }
}

/// <summary>Raised when an outbound request would reach an address the rules forbid. Carries no address or response data.</summary>
public sealed class OutboundRequestRefusedException() : Exception("The address is not allowed for a sign-in provider.");

/// <summary>
/// Makes the HTTP handler used to talk to the identity provider (by the OIDC handler and the settings test).
/// Tests replace it with a stub provider; production always gets <see cref="OutboundHttp.CreateGuardedHandler"/>.
/// </summary>
public class OidcHttpHandlerFactory
{
    public virtual HttpMessageHandler Create() => OutboundHttp.CreateGuardedHandler();
}

public sealed record DiscoveryCheck(bool Ok, string Detail);

/// <summary>
/// Fetches only <c>&lt;issuer&gt;/.well-known/openid-configuration</c> and checks it, with a short timeout and a
/// size cap. Returns one of a few fixed summaries: never the response body or an exception message, and nothing
/// from the provider is logged.
/// </summary>
public sealed class OidcDiscoveryProbe(OidcHttpHandlerFactory handlers)
{
    public const string Ok = "The provider answered and its issuer matches.";
    public const string Unreachable = "The provider could not be reached.";
    public const string Refused = "That address is not allowed for a sign-in provider (link-local, cloud metadata or unspecified).";
    public const string NoDocument = "The provider did not return a usable discovery document.";
    public const string IssuerMismatch = "The provider's discovery document names a different issuer from the one entered. It must match exactly.";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    public const int MaxBytes = 64 * 1024;

    public static string DiscoveryUrl(string issuer) => issuer.TrimEnd('/') + "/.well-known/openid-configuration";

    public async Task<DiscoveryCheck> CheckAsync(string? issuer, CancellationToken ct)
    {
        if (OutboundHttp.ValidateIssuer(issuer) is { } invalid) return new(false, invalid);

        using var client = new HttpClient(handlers.Create(), disposeHandler: true) { Timeout = Timeout };
        byte[] body;
        try
        {
            using var response = await client.GetAsync(DiscoveryUrl(issuer!), HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK) return new(false, NoDocument); // includes every redirect
            body = await ReadCappedAsync(response, ct);
        }
        catch (Exception ex) when (OutboundHttp.IsRefusal(ex))
        {
            return new(false, Refused);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new(false, Unreachable);
        }
        catch (DocumentTooLargeException)
        {
            return new(false, NoDocument);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(false, NoDocument);
            if (!root.TryGetProperty("issuer", out var iss) || iss.ValueKind != JsonValueKind.String) return new(false, NoDocument);
            if (!string.Equals(iss.GetString(), issuer, StringComparison.Ordinal)) return new(false, IssuerMismatch);
            foreach (var endpoint in new[] { "authorization_endpoint", "token_endpoint", "jwks_uri" })
            {
                if (!root.TryGetProperty(endpoint, out var value) || value.ValueKind != JsonValueKind.String) return new(false, NoDocument);
                var url = value.GetString();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || !(uri.Scheme == Uri.UriSchemeHttps || OutboundHttp.IsLoopbackHttp(url))) return new(false, NoDocument);
            }
            return new(true, Ok);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // GetString refuses a lone surrogate escape with InvalidOperationException, not JsonException: no document either way.
            return new(false, NoDocument);
        }
    }

    private static async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > MaxBytes) throw new DocumentTooLargeException();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes) throw new DocumentTooLargeException();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private sealed class DocumentTooLargeException : Exception;
}
