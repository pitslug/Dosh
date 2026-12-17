using System.Net;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using ProxyNetwork = Microsoft.AspNetCore.HttpOverrides.IPNetwork;

namespace Budgeting.Api.Auth;

/// <summary>
/// Honours X-Forwarded-For, -Proto and -Host only when they come from a proxy listed in <c>TRUSTED_PROXIES</c>
/// (addresses or CIDR ranges, comma-separated; default loopback, the private IPv4 ranges and <c>fc00::/7</c>). This
/// decides the client address used for rate limiting and whether the request counts as HTTPS for the Secure cookie flag.
/// The options are resolved at start-up (<see cref="SignInStartup"/>), so a malformed value stops it (docs/SPEC.md 4.1d).
/// <c>none</c> alone (case and surrounding spaces ignored) switches forwarded headers off entirely: never an empty trust
/// list with the middleware on, which the framework reads as "believe every address" (docs/SPEC.md 4.34 and 6).
/// </summary>
public static class ForwardedHeadersSetup
{
    /// <summary>The <c>TRUSTED_PROXIES</c> word that believes no forwarded header from anyone.</summary>
    public const string None = "none";

    public static bool IsNone(string value) => value.Trim().Equals(None, StringComparison.OrdinalIgnoreCase);

    public static void Configure(ForwardedHeadersOptions options, AuthSettings settings)
    {
        options.KnownProxies.Clear();
        options.KnownNetworks.Clear();
        if (IsNone(settings.TrustedProxies))
        {
            options.ForwardedHeaders = ForwardedHeaders.None;
            return;
        }
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        // Walk back through every trusted hop and stop at the first untrusted one.
        options.ForwardLimit = null;
        foreach (var network in ParseTrustedProxies(settings.TrustedProxies)) options.KnownNetworks.Add(network);
    }

    /// <summary>
    /// The networks in a <c>TRUSTED_PROXIES</c> value. Throws <see cref="TrustedProxiesException"/> for an entry that is
    /// neither an address nor a CIDR range, and for a value with no entries at all: an empty trust list would make the
    /// framework believe every address.
    /// </summary>
    public static IReadOnlyList<ProxyNetwork> ParseTrustedProxies(string value)
    {
        var networks = new List<ProxyNetwork>();
        foreach (var entry in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(entry, out var address))
                networks.Add(new ProxyNetwork(address, address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128));
            else if (System.Net.IPNetwork.TryParse(entry, out var range))
                networks.Add(new ProxyNetwork(range.BaseAddress, range.PrefixLength));
            else
                throw new TrustedProxiesException();
        }
        if (networks.Count == 0) throw new TrustedProxiesException();
        return networks;
    }

    /// <summary>The networks as the start-up summary lists them, for example <c>10.0.0.0/8,fc00::/7</c>, or <c>none</c>.</summary>
    public static string Describe(ForwardedHeadersOptions options) => options.ForwardedHeaders == ForwardedHeaders.None ? None :
        string.Join(",", options.KnownNetworks.Select(n => $"{n.Prefix}/{n.PrefixLength}")
            .Concat(options.KnownProxies.Select(p => $"{p}/{(p.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)}")));

    /// <summary>
    /// True when a request from <paramref name="remote"/> would have its forwarded headers believed, judged exactly as the
    /// framework's forwarded-headers middleware judges it: a match on either the address as it arrived or, for an
    /// IPv4-mapped address, its IPv4 form.
    /// </summary>
    public static bool IsTrusted(ForwardedHeadersOptions options, IPAddress remote)
    {
        if (options.ForwardedHeaders == ForwardedHeaders.None) return false;
        bool Matches(IPAddress a) => options.KnownProxies.Contains(a) || options.KnownNetworks.Any(n => n.Contains(a));
        return Matches(remote) || (remote.IsIPv4MappedToIPv6 && Matches(remote.MapToIPv4()));
    }

    public static IPAddress Fold(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

/// <summary><c>TRUSTED_PROXIES</c> is malformed. Carries nothing from the value, which is never logged.</summary>
public sealed class TrustedProxiesException() : Exception("TRUSTED_PROXIES has an entry that is neither an address nor a CIDR range, or no entries.");

/// <summary>
/// Puts the untrusted-forwarding log and then the forwarded-headers middleware at the very front of the pipeline, before
/// authentication, without editing Program.cs.
/// </summary>
public sealed class ForwardedHeadersStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseMiddleware<UntrustedForwardingLog>();
        app.UseForwardedHeaders();
        next(app);
    };
}

/// <summary>
/// Logs <c>ForwardedHeadersIgnored</c> when a request carries forwarded headers from an address that is not trusted: the
/// address only (folded to IPv4 when mapped), never a header value, once per address and for at most
/// <see cref="MaxAddresses"/> addresses per run. Changes nothing about the request: the next middleware ignores those headers.
/// </summary>
public sealed class UntrustedForwardingLog(RequestDelegate next, IOptions<ForwardedHeadersOptions> options, ILoggerFactory loggers)
{
    public const int MaxAddresses = 20;

    private readonly ForwardedHeadersOptions _options = options.Value;
    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.SignInCategory);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public Task InvokeAsync(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        var headers = context.Request.Headers;
        if (remote is not null
            && (headers.ContainsKey(ForwardedHeadersDefaults.XForwardedForHeaderName)
                || headers.ContainsKey(ForwardedHeadersDefaults.XForwardedProtoHeaderName)
                || headers.ContainsKey(ForwardedHeadersDefaults.XForwardedHostHeaderName))
            && !ForwardedHeadersSetup.IsTrusted(_options, remote))
        {
            var address = ForwardedHeadersSetup.Fold(remote).ToString();
            bool first;
            lock (_seen) first = _seen.Count < MaxAddresses && _seen.Add(address);
            if (first) AppEvents.ForwardedHeadersIgnored(_logger, address);
        }
        return next(context);
    }
}
