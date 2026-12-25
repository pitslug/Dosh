using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Budgeting.Tray.Rules.Tests;

/// <summary>The rule over Windows' own table, with this process's connections (docs/SPEC.md 4.34 "Pages left behind").</summary>
[SupportedOSPlatform("windows")]
public class PortConnectionsWindowsOnlyTests
{
    private static bool Held(int port, int serverProcess) => PortConnections.HeldElsewhere(ConnectionTable.Read(), port, serverProcess);

    [WindowsFact]
    public async Task A_real_connection_is_held_by_its_own_process_until_the_browsers_end_closes()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var browser = new TcpClient();
        await browser.ConnectAsync(IPAddress.Loopback, port);
        using var kept = await listener.AcceptTcpClientAsync();
        listener.Stop(); // as a program that lost the port: it keeps what it accepted

        Assert.False(Held(port, Environment.ProcessId));
        Assert.True(Held(port, Environment.ProcessId + 1));

        browser.Close();
        Assert.True(SpinWait.SpinUntil(() => !Held(port, Environment.ProcessId + 1), TimeSpan.FromSeconds(30)));
    }

    [WindowsFact]
    public async Task A_real_connection_to_another_of_the_PCs_addresses_is_not_held()
    {
        var elsewhere = IPAddress.Parse("127.0.0.2");
        var listener = new TcpListener(elsewhere, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        await client.ConnectAsync(elsewhere, port);
        using var kept = await listener.AcceptTcpClientAsync();

        Assert.False(Held(port, Environment.ProcessId + 1));
        listener.Stop();
    }
}
