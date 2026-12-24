using System.Net;
using System.Net.Sockets;
using System.Text;
using Budgeting.Api.SameAccount;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.SameAccount;

/// <summary>The app on its real web server, listening on a free port of 127.0.0.1.</summary>
internal sealed class ListeningApp : IDisposable
{
    private readonly TestHost _host = new();
    private readonly WebApplicationFactory<Program> _app;

    /// <summary><paramref name="peers"/> stands in for Windows; null leaves whatever the app registered.</summary>
    public ListeningApp(string kind, IPeers? peers)
    {
        _host.Settings["INSTALL_KIND"] = kind;
        _host.Settings["AllowedHosts"] = "127.0.0.1";
        _app = _host.WithWebHostBuilder(b => b
            .ConfigureLogging(l => l.AddProvider(Logs))
            .ConfigureTestServices(s => { if (peers is not null) s.AddSingleton(peers); }));
        // By address, as ASPNETCORE_URLS gives it, so the test goes through the same way in as the tray's server.
        _app.UseKestrel();
        _host.Settings["urls"] = "http://127.0.0.1:0";
        _app.StartServer();
        Address = _app.ClientOptions.BaseAddress;
    }

    public RecordingLogs Logs { get; } = new();
    public Uri Address { get; }
    public IServiceProvider Services => _app.Services;

    public void Dispose()
    {
        _app.Dispose();
        _host.Dispose();
    }

    /// <summary>What the server sends back on a new connection of its own: its status line, or empty when it closes with no answer.</summary>
    public async Task<string> AskAsync()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(60)); // only a hang reaches it
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, Address.Port, enough.Token);
            await socket.SendAsync(Encoding.ASCII.GetBytes($"GET /api/health HTTP/1.1\r\nHost: 127.0.0.1:{Address.Port}\r\nConnection: close\r\n\r\n"), enough.Token);
            var text = new StringBuilder();
            var buffer = new byte[4096];
            while (await socket.ReceiveAsync(buffer, enough.Token) is > 0 and var read) text.Append(Encoding.ASCII.GetString(buffer, 0, read));
            return text.ToString().Split('\r')[0];
        }
        catch (SocketException)
        {
            return "";
        }
    }
}

/// <summary>
/// The rule at the real web server's connections (docs/SPEC.md 4.34 "This Windows account only"): a refused one is closed
/// before any request is read, and only the Windows app asks at all.
/// </summary>
public class SameAccountConnectionTests
{
    private const string Answered = "HTTP/1.1 200 OK";

    [Fact]
    public async Task The_Windows_app_answers_a_program_of_its_own_account()
    {
        using var app = new ListeningApp("windows", new FakePeers());

        Assert.Equal(Answered, await app.AskAsync());
    }

    [Fact]
    public async Task The_Windows_app_closes_another_accounts_connection_without_an_answer_and_says_so_once()
    {
        using var app = new ListeningApp("windows", new FakePeers { AccountSid = FakePeers.SomeoneElse });

        for (var i = 0; i < 5; i++) Assert.Equal("", await app.AskAsync());

        var warning = Assert.Single(app.Logs.Records, r => r.Level >= LogLevel.Warning && r.Text.StartsWith("Connection refused", StringComparison.Ordinal));
        Assert.Equal(["Refused"], warning.Values.Keys);
        Assert.DoesNotContain(app.Logs.Records, r => r["Path"] is not null || r.Text.Contains("/api/health", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_account_is_asked_for_once_a_connection_not_once_a_request()
    {
        var peers = new FakePeers();
        using var app = new ListeningApp("windows", peers);
        using var client = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 1 }) { BaseAddress = app.Address };

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("api/health")).StatusCode);

        Assert.Equal(2, peers.Asked.Count); // the two reads of one look
    }

    [Fact]
    public async Task A_server_never_asks()
    {
        var peers = new FakePeers { AccountSid = FakePeers.SomeoneElse };
        using var app = new ListeningApp("server", peers);

        Assert.Equal(Answered, await app.AskAsync());
        Assert.Empty(peers.Asked);
    }

    [Fact]
    public void A_server_registers_nothing_that_could_ask_Windows()
    {
        using var host = new TestHost();
        Assert.Null(host.Services.GetService<IPeers>());
        Assert.Null(host.Services.GetService<SameAccountRule>());

        using var windows = new TestHost { Settings = { ["INSTALL_KIND"] = "windows" } };
        Assert.NotNull(windows.Services.GetService<SameAccountRule>());
    }
}
