using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using ProxyNetwork = Microsoft.AspNetCore.HttpOverrides.IPNetwork;

namespace Budgeting.Api.Auth;

/// <summary>
/// Honours X-Forwarded-For, -Proto and -Host only when they come from a proxy listed in <c>TRUSTED_PROXIES</c>
/// (addresses or CIDR ranges, comma-separated; default loopback and the private IPv4 ranges). This decides the
/// client address used for rate limiting and whether the request counts as HTTPS for the Secure cookie flag.
/// </summary>
public static class ForwardedHeadersSetup
{
    public static void Configure(ForwardedHeadersOptions options, AuthSettings settings)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        // Walk back through every trusted hop and stop at the first untrusted one.
        options.ForwardLimit = null;
        options.KnownProxies.Clear();
        options.KnownNetworks.Clear();
        foreach (var network in ParseTrustedProxies(settings.TrustedProxies)) options.KnownNetworks.Add(network);
    }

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
                throw new InvalidOperationException($"TRUSTED_PROXIES has an entry that is neither an address nor a CIDR range: '{entry}'.");
        }
        return networks;
    }
}

/// <summary>
/// Puts the forwarded-headers middleware at the very front of the pipeline, before authentication,
/// without editing Program.cs.
/// </summary>
public sealed class ForwardedHeadersStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseForwardedHeaders();
        next(app);
    };
}
