using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Budgeting.Api.SameAccount;

/// <summary>
/// <see cref="SameAccountRule"/>'s questions put to Windows, through documented calls that need no right an ordinary account
/// lacks. The only file that calls Windows for them, and made only on the Windows app.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPeers : IPeers
{
    public WindowsPeers()
    {
        using var me = WindowsIdentity.GetCurrent();
        OwnAccountSid = me.User?.Value;
    }

    public string? OwnAccountSid { get; }

    // ---- Whose end it is: the PC's table of TCP connections.

    public int? ClientProcess(IPEndPoint client, IPEndPoint server)
    {
        if (client.AddressFamily != server.AddressFamily) return null;
        return client.AddressFamily switch
        {
            // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, process id.
            AddressFamily.InterNetwork => Find(client, server, rowSize: 24, state: 0, localAddress: 4, localPort: 8, remoteAddress: 12, remotePort: 16, processId: 20),
            // MIB_TCP6ROW_OWNER_PID: local address, scope and port, remote address, scope and port, state, process id.
            AddressFamily.InterNetworkV6 => Find(client, server, rowSize: 56, state: 48, localAddress: 0, localPort: 20, remoteAddress: 24, remotePort: 44, processId: 52),
            _ => null,
        };
    }

    private static int? Find(IPEndPoint client, IPEndPoint server, int rowSize, int state, int localAddress, int localPort, int remoteAddress, int remotePort, int processId)
    {
        var table = Connections((int)client.AddressFamily);
        byte[] from = client.Address.GetAddressBytes(), to = server.Address.GetAddressBytes();
        int? found = null;
        var count = BitConverter.ToInt32(table);
        for (var i = 0; i < count; i++)
        {
            var row = table.AsSpan(4 + i * rowSize, rowSize);
            // A port is in network order in the first two bytes; Windows says the other two may hold anything.
            if (BinaryPrimitives.ReadUInt16BigEndian(row[localPort..]) != client.Port
                || BinaryPrimitives.ReadUInt16BigEndian(row[remotePort..]) != server.Port
                || !row.Slice(localAddress, from.Length).SequenceEqual(from)
                || !row.Slice(remoteAddress, to.Length).SequenceEqual(to)) continue;
            // Open at the client's end. One it has begun to close waits for no answer, and its process may be gone.
            if (BitConverter.ToInt32(row[state..]) != Established || found is not null) return null;
            found = BitConverter.ToInt32(row[processId..]);
        }
        return found;
    }

    private static byte[] Connections(int family)
    {
        var size = 32 * 1024;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var table = new byte[size];
            var error = GetExtendedTcpTable(table, ref size, false, family, TcpTableOwnerPidConnections, 0);
            if (error == 0) return table;
            if (error != ErrorInsufficientBuffer) throw new Win32Exception(error);
            size += 8 * 1024; // connections made since it answered with the size it needs
        }
        throw new Win32Exception(ErrorInsufficientBuffer);
    }

    // ---- Who a process runs as: its token's user.

    public IPeerProgram? Open(int processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (!process.IsInvalid) return new Program(process);
        process.Dispose();
        return null; // gone, or not ours to look at
    }

    private sealed class Program(SafeProcessHandle process) : IPeerProgram
    {
        public string? AccountSid
        {
            get
            {
                // An ordinary program is refused the token of one run as administrator, this account's own included, and no
                // documented call tells the account without that right.
                if (!OpenProcessToken(process, TokenQuery, out var token)) return null;
                string sid;
                using (token)
                {
                    var user = new byte[256]; // TOKEN_USER, then the SID it points at (68 bytes at most)
                    var pinned = GCHandle.Alloc(user, GCHandleType.Pinned);
                    try
                    {
                        if (!GetTokenInformation(token, TokenUser, pinned.AddrOfPinnedObject(), user.Length, out _)) return null;
                        sid = new SecurityIdentifier(Marshal.ReadIntPtr(pinned.AddrOfPinnedObject())).Value;
                    }
                    finally
                    {
                        pinned.Free();
                    }
                }
                // Ended: its socket lives on in some other program it was handed to.
                return GetExitCodeProcess(process, out var code) && code == StillActive ? sid : null;
            }
        }

        public void Dispose() => process.Dispose();
    }

    // ---- Windows.

    private const int Established = 5; // MIB_TCP_STATE_ESTAB
    private const int TcpTableOwnerPidConnections = 4;
    private const int ErrorInsufficientBuffer = 122;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 8;
    private const int TokenUser = 1;
    private const uint StillActive = 259;

    [DllImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetExtendedTcpTable(byte[] table, ref int size, bool order, int family, int tableClass, int reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int what, nint buffer, int size, out int needed);
}
