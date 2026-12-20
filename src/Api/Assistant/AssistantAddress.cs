using System.Net;
using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Assistant;

/// <summary>Who could reach the address an assistant is given, as far as the server can tell from it.</summary>
public enum AssistantReach { Computer, Network, Http, Internet }

/// <summary>
/// The address to give an assistant and the sentence about it (docs/SPEC.md 4.40), judged only from the address the
/// administrator opened the page through. <see cref="AssistantReach.Internet"/> never says it can be reached from outside.
/// </summary>
public static class AssistantAddress
{
    public const string InternetWords = "Claude's website and apps connect over the internet, so this address must work away from home.";
    public const string NetworkWords = "This address only works on your own network, so Claude's website and apps can't use it. Claude Code on a computer at home can.";
    public const string ComputerWords = "This address only works on this computer, so Claude's website and apps can't use it. Claude Code on this computer can.";
    public const string HttpWords = "Claude's website and apps need an HTTPS address with no port number, so they can't use this one.";

    public static string Of(HttpRequest request) => $"{request.Scheme}://{request.Host}{request.PathBase}{McpEndpoint.Path}";

    public static AssistantReach ReachOf(HttpRequest request)
    {
        var host = request.Host.Host.Trim('[', ']');
        if (IsThisComputer(host)) return AssistantReach.Computer;
        if (!PublicAddress.LooksPublic(host)) return AssistantReach.Network;
        // Claude's website and apps connect over HTTPS on port 443 alone (checked 20 December 2026).
        return request.IsHttps && request.Host.Port is null or 443 ? AssistantReach.Internet : AssistantReach.Http;
    }

    public static string Words(AssistantReach reach) => reach switch
    {
        AssistantReach.Computer => ComputerWords,
        AssistantReach.Network => NetworkWords,
        AssistantReach.Http => HttpWords,
        _ => InternetWords,
    };

    private static bool IsThisComputer(string host)
    {
        if (IPAddress.TryParse(host, out var address)) return IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }
}
