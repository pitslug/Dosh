using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Budgeting.Tray.Rules;

/// <summary>Windows' table of IPv4 connections, each with its process, as <see cref="PortConnections"/> reads it.</summary>
[SupportedOSPlatform("windows")]
public static class ConnectionTable
{
    private const int InterNetwork = 2;
    private const int TcpTableOwnerPidConnections = 4;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>Throws <see cref="Win32Exception"/> when Windows does not give it.</summary>
    public static byte[] Read()
    {
        // Doubled each time, so connections being made meanwhile cannot keep it too small.
        for (var size = 64 * 1024; size <= 64 * 1024 * 1024; size *= 2)
        {
            var table = new byte[size];
            var needed = size;
            var error = GetExtendedTcpTable(table, ref needed, false, InterNetwork, TcpTableOwnerPidConnections, 0);
            if (error == 0) return table;
            if (error != ErrorInsufficientBuffer) throw new Win32Exception(error);
        }
        throw new Win32Exception(ErrorInsufficientBuffer);
    }

    [DllImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetExtendedTcpTable(byte[] table, ref int size, bool order, int family, int tableClass, int reserved);
}
