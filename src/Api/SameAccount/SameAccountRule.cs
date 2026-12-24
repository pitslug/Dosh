using System.Net;

namespace Budgeting.Api.SameAccount;

/// <summary>A program, held open while it is looked at, so its process id cannot pass to another program meanwhile.</summary>
public interface IPeerProgram : IDisposable
{
    /// <summary>
    /// The SID of the Windows account the program runs under, or null when it cannot be told: the program has gone, or
    /// this one may not look (another account's program, and this account's own when it was run as administrator).
    /// </summary>
    string? AccountSid { get; }
}

/// <summary>What the rule asks of Windows. <see cref="WindowsPeers"/> is the real one; tests give a fake.</summary>
public interface IPeers
{
    /// <summary>The SID of the account this server runs under, or null when there is none to compare with.</summary>
    string? OwnAccountSid { get; }

    /// <summary>
    /// The id of the process holding the client's end of an open connection: the one whose local end is
    /// <paramref name="client"/> and whose remote end is <paramref name="server"/>. Null when no one process is found.
    /// </summary>
    int? ClientProcess(IPEndPoint client, IPEndPoint server);

    /// <summary>The program with this process id, or null when there is none.</summary>
    IPeerProgram? Open(int processId);
}

/// <summary>
/// Whether a connection to the Windows app comes from a program of this Windows account (docs/SPEC.md 4.34 "This Windows
/// account only"). Loopback is shared by every account on the PC, and a browser sends its cookies for 127.0.0.1 to any port,
/// so neither the address, the port nor a cookie says who is there. Anything that cannot be told is refused, and so is every
/// other account, SYSTEM included: a service that passes connections on (BITS, a security product) carries any account's, and its
/// own account says nothing about who asked.
/// </summary>
public sealed class SameAccountRule(IPeers peers)
{
    /// <summary>
    /// Whether the connection may go on. <paramref name="remote"/> and <paramref name="local"/> are its two ends as this
    /// server sees them, so the client's row has them the other way round.
    /// </summary>
    public bool Accepts(EndPoint? remote, EndPoint? local)
    {
        try
        {
            return remote is IPEndPoint client && local is IPEndPoint server && IsOurs(PlainIPv4(client), PlainIPv4(server));
        }
        catch (Exception)
        {
            return false; // a look that failed says nothing about who is there
        }
    }

    private bool IsOurs(IPEndPoint client, IPEndPoint server)
    {
        // 0 is an end no process holds any more, and 4 the kernel, which is no program of anyone's.
        if (peers.ClientProcess(client, server) is not { } processId || processId <= 4) return false;
        using var program = peers.Open(processId);
        if (program?.AccountSid is not { } account || account != peers.OwnAccountSid) return false;
        // Windows keeps a process id from being used again while a socket its process made is open. So the connection still
        // open and still under the same id means the program just looked at is the one that made it, not a later program that
        // was given a dead one's id.
        return peers.ClientProcess(client, server) == processId;
    }

    private static IPEndPoint PlainIPv4(IPEndPoint end) =>
        end.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(end.Address.MapToIPv4(), end.Port) : end;
}
