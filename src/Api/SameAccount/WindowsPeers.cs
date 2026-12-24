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
    private readonly string _windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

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
        var error = Marshal.GetLastPInvokeError();
        process.Dispose();
        // There, but not ours to look at: another account's, or SYSTEM's, which the services may still tell.
        return error == ErrorAccessDenied ? new Program(null) : null;
    }

    private sealed class Program(SafeProcessHandle? process) : IPeerProgram
    {
        public string? AccountSid
        {
            get
            {
                // An ordinary program is refused the token of one run as administrator, this account's own included, and no
                // documented call tells the account without that right.
                if (process is null || !OpenProcessToken(process, TokenQuery, out var token)) return null;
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

        public void Dispose() => process?.Dispose();
    }

    // ---- SYSTEM's services, which any account may list.

    public bool IsInstalledSystemService(int processId)
    {
        var manager = OpenSCManagerW(null, null, ScManagerEnumerateService);
        if (manager == 0) return false;
        try
        {
            var installed = false;
            foreach (var (name, type) in RunningServices(manager, processId))
            {
                // A process several services share counts only when every one of them does.
                var (account, command) = Config(manager, name);
                if (!IsInstalledSystemProgram(type, account, command, _windowsFolder)) return false;
                installed = true;
            }
            return installed;
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    /// <summary>
    /// Whether a service with these settings runs as SYSTEM and is a program from outside Windows' own folder. Windows' own
    /// (BITS, Windows Installer) act for whoever asks them. A service each signed-in person has a copy of runs as that person
    /// whatever its settings say, so its kind is refused.
    /// </summary>
    public static bool IsInstalledSystemProgram(uint serviceType, string? account, string? command, string windowsFolder)
    {
        if ((serviceType & ~ServiceInteractive) is not (ServiceOwnProcess or ServiceShareProcess)) return false;
        if (account is null || !(account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)
                || account.Equals(@".\LocalSystem", StringComparison.OrdinalIgnoreCase)
                || account.Equals(@"NT AUTHORITY\SYSTEM", StringComparison.OrdinalIgnoreCase))) return false;

        var path = Environment.ExpandEnvironmentVariables(command ?? "").Trim().TrimStart('"').Replace('/', '\\');
        if (path.StartsWith(@"\??\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        return path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'
            && !path.Contains(@"\..\", StringComparison.Ordinal)
            && !path.StartsWith(windowsFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static List<(string Name, uint Type)> RunningServices(nint manager, int processId)
    {
        var found = new List<(string, uint)>();
        uint resume = 0;
        const int size = 256 * 1024; // the most Windows takes
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            bool more;
            do
            {
                more = false;
                if (!EnumServicesStatusExW(manager, 0, ServiceWin32, ServiceActive, buffer, size, out _, out var count, ref resume, null))
                {
                    if (Marshal.GetLastPInvokeError() != ErrorMoreData) throw new Win32Exception();
                    more = true;
                }
                for (var i = 0; i < count; i++)
                {
                    var service = Marshal.PtrToStructure<ServiceStatusProcess>(buffer + i * Marshal.SizeOf<ServiceStatusProcess>());
                    if (service.ProcessId == processId) found.Add((Marshal.PtrToStringUni(service.Name)!, service.Type));
                }
            } while (more);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return found;
    }

    private static (string? Account, string? Command) Config(nint manager, string name)
    {
        var service = OpenServiceW(manager, name, ServiceQueryConfig);
        if (service == 0) return default;
        const int size = 8 * 1024; // the most Windows gives
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryServiceConfigW(service, buffer, size, out _)) return default;
            var config = Marshal.PtrToStructure<QueryServiceConfig>(buffer);
            return (Marshal.PtrToStringUni(config.StartName), Marshal.PtrToStringUni(config.BinaryPathName));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(service);
        }
    }

    // ---- Windows.

    private const int Established = 5; // MIB_TCP_STATE_ESTAB
    private const int TcpTableOwnerPidConnections = 4;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 8;
    private const int TokenUser = 1;
    private const uint StillActive = 259;
    private const uint ScManagerEnumerateService = 4;
    private const uint ServiceQueryConfig = 1;
    private const uint ServiceWin32 = 0x30;
    private const uint ServiceActive = 1;
    private const uint ServiceOwnProcess = 0x10;
    private const uint ServiceShareProcess = 0x20;
    private const uint ServiceInteractive = 0x100;

    /// <summary>ENUM_SERVICE_STATUS_PROCESSW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public nint Name, DisplayName;
        public uint Type, State, ControlsAccepted, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint, ProcessId, Flags;
    }

    /// <summary>QUERY_SERVICE_CONFIGW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct QueryServiceConfig
    {
        public uint Type, StartType, ErrorControl;
        public nint BinaryPathName, LoadOrderGroup;
        public uint TagId;
        public nint Dependencies, StartName, DisplayName;
    }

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

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool EnumServicesStatusExW(nint manager, int infoLevel, uint type, uint state, nint buffer, int size,
        out int needed, out int count, ref uint resume, string? group);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenServiceW(nint manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool QueryServiceConfigW(nint service, nint buffer, int size, out int needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CloseServiceHandle(nint handle);
}
