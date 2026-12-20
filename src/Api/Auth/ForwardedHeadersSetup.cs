using System.Net;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using ProxyNetwork = System.Net.IPNetwork;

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
        options.KnownIPNetworks.Clear();
        if (IsNone(settings.TrustedProxies))
        {
            options.ForwardedHeaders = ForwardedHeaders.None;
            return;
        }
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        // Walk back through every trusted hop and stop at the first untrusted one.
        options.ForwardLimit = null;
        foreach (var network in ParseTrustedProxies(settings.TrustedProxies)) options.KnownIPNetworks.Add(network);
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
                networks.AddRange(WithIPv4Part(new ProxyNetwork(address, address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)));
            else if (TryParseRange(entry, out var range))
                networks.AddRange(WithIPv4Part(range));
            else
                throw new TrustedProxiesException();
        }
        if (networks.Count == 0) throw new TrustedProxiesException();
        return networks;
    }

    /// <summary>
    /// A range whose address, as written, is its first one. .NET 10 reads "172.18.0.5/16" as all of 172.18.0.0/16 and "10/8"
    /// as 0.0.0.0/8, which would believe addresses nobody named (docs/SPEC.md 4.1d).
    /// </summary>
    private static bool TryParseRange(string entry, out ProxyNetwork range) => ProxyNetwork.TryParse(entry, out range)
        && IPAddress.TryParse(entry.AsSpan(0, entry.IndexOf('/', StringComparison.Ordinal)), out var written) && written.Equals(range.BaseAddress);

    /// <summary>True when the list believes every IPv4 address, so anyone could claim any address.</summary>
    public static bool TrustsEveryone(ForwardedHeadersOptions options) =>
        options.ForwardedHeaders != ForwardedHeaders.None && options.KnownIPNetworks.Any(n => n.PrefixLength == 0);

    private const int MappedBits = 96;
    private static readonly IPAddress MappedBlock = IPAddress.Parse("::ffff:0:0");

    /// <summary>
    /// The range as it is judged here: every address is folded to its IPv4 form first (<see cref="MappedAddressFold"/>), so
    /// a range of IPv4-mapped addresses is the IPv4 range it stands for, and an IPv6 range wide enough to hold every mapped
    /// address (such as <c>::/0</c>) has every IPv4 address beside it.
    /// </summary>
    private static ProxyNetwork[] WithIPv4Part(ProxyNetwork range)
    {
        if (range.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) return [range];
        if (range.PrefixLength >= MappedBits)
            return range.BaseAddress.IsIPv4MappedToIPv6 ? [new ProxyNetwork(range.BaseAddress.MapToIPv4(), range.PrefixLength - MappedBits)] : [range];
        // Never asked of the network type itself, which gets mapped addresses wrong.
        return new ProxyNetwork(MappedBlock, range.PrefixLength).BaseAddress.Equals(range.BaseAddress) ? [range, new ProxyNetwork(IPAddress.Any, 0)] : [range];
    }

    /// <summary>The networks as the start-up summary lists them, for example <c>10.0.0.0/8,fc00::/7</c>, or <c>none</c>.</summary>
    public static string Describe(ForwardedHeadersOptions options) => options.ForwardedHeaders == ForwardedHeaders.None ? None :
        string.Join(",", options.KnownIPNetworks.Select(n => $"{n.BaseAddress}/{n.PrefixLength}")
            .Concat(options.KnownProxies.Select(p => $"{p}/{(p.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)}")));

    /// <summary>
    /// True when a request from <paramref name="remote"/> would have its forwarded headers believed, judged as the framework's
    /// forwarded-headers middleware judges it behind <see cref="MappedAddressFold"/>: an IPv4-mapped address by its IPv4 form only.
    /// </summary>
    public static bool IsTrusted(ForwardedHeadersOptions options, IPAddress remote)
    {
        if (options.ForwardedHeaders == ForwardedHeaders.None) return false;
        var address = Fold(remote);
        return options.KnownProxies.Contains(address) || options.KnownIPNetworks.Any(n => n.Contains(address));
    }

    public static IPAddress Fold(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

/// <summary><c>TRUSTED_PROXIES</c> is malformed. Carries nothing from the value, which is never logged.</summary>
public sealed class TrustedProxiesException() : Exception("TRUSTED_PROXIES has an entry that is neither an address nor a CIDR range, or no entries.");

/// <summary>
/// Puts the mapped-address fold, the untrusted-forwarding log and then the forwarded-headers middleware at the very front of
/// the pipeline, before authentication, without editing Program.cs.
/// </summary>
public sealed class ForwardedHeadersStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseMiddleware<MappedAddressFold>();
        app.UseMiddleware<UntrustedForwardingLog>();
        app.UseForwardedHeaders();
        next(app);
    };
}

/// <summary>
/// Puts the request's own address, and every address in <c>X-Forwarded-For</c>, in its IPv4 form when it is IPv4-mapped, so
/// no mapped address is ever compared with a range. <see cref="ProxyNetwork.Contains"/> (.NET 10) compares a mapped address
/// with the last 32 bits of an IPv6 range: the default <c>fc00::/7</c> would believe every client at 0.x or 1.x
/// (docs/SPEC.md 4.1d). Does nothing with forwarded headers off.
/// </summary>
public sealed class MappedAddressFold(RequestDelegate next, IOptions<ForwardedHeadersOptions> options)
{
    private readonly bool _on = options.Value.ForwardedHeaders != ForwardedHeaders.None;

    public Task InvokeAsync(HttpContext context)
    {
        if (_on)
        {
            if (context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } remote) context.Connection.RemoteIpAddress = remote.MapToIPv4();
            FoldForwardedFor(context.Request.Headers);
        }
        return next(context);
    }

    private static void FoldForwardedFor(IHeaderDictionary headers)
    {
        // Read and split as the forwarded-headers middleware reads it. A header naming no mapped address is left as it came.
        var entries = headers.GetCommaSeparatedValues(ForwardedHeadersDefaults.XForwardedForHeaderName);
        var changed = false;
        for (var i = 0; i < entries.Length; i++)
        {
            if (!IPEndPoint.TryParse(entries[i], out var end) || !end.Address.IsIPv4MappedToIPv6) continue;
            var address = end.Address.MapToIPv4();
            entries[i] = end.Port == 0 ? address.ToString() : new IPEndPoint(address, end.Port).ToString();
            changed = true;
        }
        if (!changed) return;
        // An entry that came in quotes around a comma goes back in them, or it would be read as two.
        headers[ForwardedHeadersDefaults.XForwardedForHeaderName] = Array.ConvertAll(entries, e => e.Contains(',', StringComparison.Ordinal) ? $"\"{e}\"" : e);
    }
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
