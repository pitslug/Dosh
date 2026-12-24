using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using Budgeting.Api.SameAccount;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Import;

namespace Budgeting.Api.Tests.SameAccount;

/// <summary>
/// The real look at the program on the other end (docs/SPEC.md 4.34 "This Windows account only"). A second account's
/// connection is tested only in CI, on a throwaway runner (<c>.github/scripts/windows-other-account-test.ps1</c>).
/// </summary>
[SupportedOSPlatform("windows")]
public class WindowsPeersWindowsOnlyTests
{
    private readonly WindowsPeers _peers = new();

    private static string Me => WindowsIdentity.GetCurrent().User!.Value;

    /// <summary>An open connection over loopback, both ends in this process.</summary>
    private static (Socket Client, Socket Server) Connect(Socket client, IPAddress address)
    {
        using var listener = new TcpListener(address, 0);
        listener.Start();
        client.Connect(address, ((IPEndPoint)listener.LocalEndpoint).Port);
        return (client, listener.AcceptSocket());
    }

    [WindowsFact]
    public void The_app_answers_this_accounts_own_programs()
    {
        using var app = new ListeningApp("windows", peers: null);

        Assert.Equal("HTTP/1.1 200 OK", app.AskAsync().GetAwaiter().GetResult());
        Assert.Equal("200", Curl($"http://127.0.0.1:{app.Address.Port}/api/health"));
    }

    /// <summary>Another process of this account asks, and says the status it was given (000 for none).</summary>
    private static string Curl(string address)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "curl.exe"), ["-s", "-o", "NUL", "-w", "%{http_code}", address])
        {
            RedirectStandardOutput = true,
        };
        using var curl = Process.Start(start)!;
        var said = curl.StandardOutput.ReadToEnd();
        curl.WaitForExit();
        return said;
    }

    [WindowsTheory]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.0.0.1", true)] // a socket for both families, as .NET's own client opens
    [InlineData("::1", false)]
    public void The_client_of_a_connection_is_found_and_known_for_this_account(string address, bool bothFamilies)
    {
        var ip = IPAddress.Parse(address);
        var (client, server) = Connect(bothFamilies
            ? new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { DualMode = true }
            : new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp), ip);
        using (client)
        using (server)
        {
            Assert.Equal(Environment.ProcessId, _peers.ClientProcess((IPEndPoint)server.RemoteEndPoint!, (IPEndPoint)server.LocalEndPoint!));
            using var program = _peers.Open(Environment.ProcessId);
            Assert.Equal(Me, program?.AccountSid);
            Assert.Equal(Me, _peers.OwnAccountSid);
            Assert.True(new SameAccountRule(_peers).Accepts(server.RemoteEndPoint, server.LocalEndPoint));
        }
    }

    [WindowsFact]
    public void Only_an_open_connection_with_both_ends_right_is_found()
    {
        var (client, server) = Connect(new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp), IPAddress.Loopback);
        using (client)
        using (server)
        {
            var (theirs, ours) = ((IPEndPoint)server.RemoteEndPoint!, (IPEndPoint)server.LocalEndPoint!);
            Assert.NotNull(_peers.ClientProcess(theirs, ours));
            Assert.Null(_peers.ClientProcess(new IPEndPoint(IPAddress.Parse("127.0.0.2"), theirs.Port), ours));
            Assert.Null(_peers.ClientProcess(theirs, new IPEndPoint(IPAddress.Parse("127.0.0.2"), ours.Port)));
            Assert.Null(_peers.ClientProcess(theirs, new IPEndPoint(ours.Address, ours.Port ^ 1)));

            client.Shutdown(SocketShutdown.Send);
            Assert.True(SpinWait.SpinUntil(() => _peers.ClientProcess(theirs, ours) is null, TimeSpan.FromSeconds(30)));
        }
    }

    [WindowsFact]
    public void A_program_that_has_ended_has_no_account_even_while_something_still_holds_it()
    {
        using var ended = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "whoami.exe")) { RedirectStandardOutput = true })!;
        ended.StandardOutput.ReadToEnd();
        ended.WaitForExit();
        _ = ended.SafeHandle; // held, so its process id still leads to it

        using var program = _peers.Open(ended.Id);

        Assert.Null(program?.AccountSid);
    }

    [WindowsFact]
    public void Windows_own_services_are_not_taken_for_an_installed_one()
    {
        // Task Scheduler runs as SYSTEM on every PC, inside Windows' own svchost.
        using var query = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), ["queryex", "Schedule"]) { RedirectStandardOutput = true })!;
        var said = query.StandardOutput.ReadToEnd();
        query.WaitForExit();
        var pid = int.Parse(System.Text.RegularExpressions.Regex.Match(said, @"PID\s*:\s*(\d+)").Groups[1].Value);

        Assert.True(pid > 4);
        Assert.False(_peers.IsInstalledSystemService(pid));
        Assert.False(_peers.IsInstalledSystemService(Environment.ProcessId));
    }

    private const string Windows = @"C:\Windows";

    [WindowsTheory]
    [InlineData(0x10u, "LocalSystem", "\"C:\\Program Files\\Shield\\shield.exe\" -service", true)]
    [InlineData(0x110u, "localsystem", @"C:\Program Files\Shield\shield.exe", true)]
    [InlineData(0x20u, @".\LocalSystem", @"C:\ProgramData\Shield\shield.exe", true)]
    [InlineData(0x10u, @"NT AUTHORITY\SYSTEM", @"\??\D:\Shield\shield.exe", true)]
    [InlineData(0x10u, @"NT AUTHORITY\LocalService", @"C:\Program Files\Shield\shield.exe", false)]
    [InlineData(0x10u, @"NT AUTHORITY\NetworkService", @"C:\Program Files\Shield\shield.exe", false)]
    [InlineData(0x10u, @".\someone", @"C:\Program Files\Shield\shield.exe", false)]
    [InlineData(0x10u, null, @"C:\Program Files\Shield\shield.exe", false)]
    // A service each signed-in person has a copy of runs under their account, whatever its settings say.
    [InlineData(0x50u, "LocalSystem", @"C:\Program Files\Shield\shield.exe", false)]
    [InlineData(0xE0u, "LocalSystem", @"C:\Program Files\Shield\shield.exe", false)]
    [InlineData(0x01u, "LocalSystem", @"C:\Program Files\Shield\shield.sys", false)]
    // Windows' own fetch addresses for any account that asks: BITS, Windows Installer.
    [InlineData(0x20u, "LocalSystem", @"C:\WINDOWS\System32\svchost.exe -k netsvcs -p", false)]
    [InlineData(0x10u, "LocalSystem", "\"c:/windows/system32/msiexec.exe\" /V", false)]
    [InlineData(0x10u, "LocalSystem", @"\??\C:\Windows\System32\a.exe", false)]
    [InlineData(0x10u, "LocalSystem", @"%SystemRoot%\System32\svchost.exe -k a", false)]
    [InlineData(0x10u, "LocalSystem", @"\SystemRoot\System32\a.exe", false)]
    [InlineData(0x10u, "LocalSystem", @"system32\a.exe", false)]
    [InlineData(0x10u, "LocalSystem", "", false)]
    [InlineData(0x10u, "LocalSystem", null, false)]
    public void An_installed_service_is_known_by_its_kind_account_and_place(uint kind, string? account, string? command, bool installed) =>
        Assert.Equal(installed, WindowsPeers.IsInstalledSystemProgram(kind, account, command, Windows));

    /// <summary>Not a check of a figure: what one look costs, printed (Windows only).</summary>
    [MeasurementFact("MEASURE_SAME_ACCOUNT")]
    public void Measure_what_a_connection_costs()
    {
        var (client, server) = Connect(new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp), IPAddress.Loopback);
        using (client)
        using (server)
        {
            var rule = new SameAccountRule(_peers);
            for (var i = 0; i < 50; i++) rule.Accepts(server.RemoteEndPoint, server.LocalEndPoint);
            var from = Stopwatch.GetTimestamp();
            for (var i = 0; i < 500; i++) rule.Accepts(server.RemoteEndPoint, server.LocalEndPoint);
            Console.WriteLine($"One look: {Stopwatch.GetElapsedTime(from).TotalMilliseconds / 500:F3} ms");
            from = Stopwatch.GetTimestamp();
            for (var i = 0; i < 100; i++) _peers.IsInstalledSystemService(Environment.ProcessId);
            Console.WriteLine($"One look through the services: {Stopwatch.GetElapsedTime(from).TotalMilliseconds / 100:F3} ms");
        }
    }
}

public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Asks Windows itself. Runs in the Windows job.";
    }
}
