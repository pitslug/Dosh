using System.Buffers.Binary;

namespace Budgeting.Tray.Rules;

/// <summary>
/// Whether a program other than the server still holds an open connection at the server's port (docs/SPEC.md 4.34 "Pages left
/// behind"). A program that had the port while the server was away loses it when the server starts, but keeps the connections a
/// browser made to it, and a browser sends its next request over one it still has. The tray asks this before it opens a page.
/// </summary>
public static class PortConnections
{
    private const int RowSize = 24; // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, process id
    private static ReadOnlySpan<byte> Loopback => [127, 0, 0, 1];
    private const int Established = 5; // MIB_TCP_STATE_ESTAB: one that either end has begun to close carries no new request

    /// <summary>
    /// Reads Windows' table of IPv4 connections (<c>MIB_TCPTABLE_OWNER_PID</c>), for the end at 127.0.0.1 and
    /// <paramref name="port"/>, the only place the pages are: the browser's own end has another port, and Windows lets another
    /// program have the same port at the PC's other addresses, where nobody asks for the pages.
    /// </summary>
    public static bool HeldElsewhere(ReadOnlySpan<byte> table, int port, int serverProcess)
    {
        var count = BitConverter.ToInt32(table);
        for (var i = 0; i < count; i++)
        {
            var row = table.Slice(4 + i * RowSize, RowSize);
            // A port is in network order in the first two bytes; Windows says the other two may hold anything.
            if (BitConverter.ToInt32(row) == Established
                && row.Slice(4, 4).SequenceEqual(Loopback)
                && BinaryPrimitives.ReadUInt16BigEndian(row[8..]) == port
                && BitConverter.ToInt32(row[20..]) != serverProcess) return true;
        }
        return false;
    }
}
