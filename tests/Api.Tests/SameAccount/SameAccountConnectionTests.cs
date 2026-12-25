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
    public ListeningApp(string kind, IPeers? peers, string? appName = null, TimeSpan? patience = null)
    {
        _host.Settings["INSTALL_KIND"] = kind;
        _host.Settings["AllowedHosts"] = "127.0.0.1";
        if (appName is not null) _host.Settings["APP_NAME"] = appName;
        _app = _host.WithWebHostBuilder(b => b
            .ConfigureLogging(l => l.AddProvider(Logs))
            .ConfigureTestServices(s =>
            {
                if (peers is not null) s.AddSingleton(peers);
                if (patience is { } wait) s.AddSingleton(new RefusalPage("Test", wait));
            }));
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

    public string Request => $"GET /api/health HTTP/1.1\r\nHost: 127.0.0.1:{Address.Port}\r\nCookie: a=secret\r\nConnection: close\r\n\r\n";

    public async Task<Socket> ConnectAsync()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, Address.Port);
        return socket;
    }

    /// <summary>The status line the server gives a request on a new connection of its own.</summary>
    public async Task<string> AskAsync()
    {
        using var socket = await ConnectAsync();
        await socket.SendAsync(Encoding.ASCII.GetBytes(Request));
        return (await ReadAsync(socket)).Split('\r')[0];
    }

    /// <summary>Everything the server sends until it closes. A reset throws, as it would lose a browser its page.</summary>
    public static async Task<string> ReadAsync(Socket socket)
    {
        using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(60)); // only a hang reaches it
        using var all = new MemoryStream();
        var buffer = new byte[4096];
        while (await socket.ReceiveAsync(buffer, enough.Token) is > 0 and var read) all.Write(buffer, 0, read);
        return Encoding.UTF8.GetString(all.ToArray());
    }
}

/// <summary>
/// The rule at the real web server's connections (docs/SPEC.md 4.34 "This Windows account only"): a refused one is given
/// one fixed page and closed without its request being read, and only the Windows app asks at all.
/// </summary>
public class SameAccountConnectionTests
{
    private const string Answered = "HTTP/1.1 200 OK";
    private const string Refused = "HTTP/1.1 403 Forbidden";

    [Fact]
    public async Task The_Windows_app_answers_a_program_of_its_own_account()
    {
        using var app = new ListeningApp("windows", new FakePeers());

        Assert.Equal(Answered, await app.AskAsync());
    }

    [Fact]
    public async Task The_Windows_app_gives_another_account_the_refusal_page_only_and_says_so_once()
    {
        using var app = new ListeningApp("windows", new FakePeers { AccountSid = FakePeers.SomeoneElse });

        for (var i = 0; i < 5; i++) Assert.Equal(Refused, await app.AskAsync());

        var warning = Assert.Single(app.Logs.Records, r => r.Level >= LogLevel.Warning && r.Text.StartsWith("Connection refused", StringComparison.Ordinal));
        Assert.Equal(["Refused"], warning.Values.Keys);
        Assert.DoesNotContain(app.Logs.Records, r => r["Path"] is not null || r.Text.Contains("/api/health", StringComparison.Ordinal));
    }

    private static FakePeers Another => new() { AccountSid = FakePeers.SomeoneElse };

    [Fact]
    public async Task The_refusal_page_is_fixed_and_says_nothing_of_the_request_or_this_PC()
    {
        using var app = new ListeningApp("windows", Another, appName: "Tom & <b>Jo</b>");
        using var socket = await app.ConnectAsync();
        await socket.SendAsync(Encoding.ASCII.GetBytes(app.Request));

        var parts = (await ListeningApp.ReadAsync(socket)).Split("\r\n\r\n", 2);

        Assert.Equal(
            [
                Refused, "Content-Type: text/html; charset=utf-8", $"Content-Length: {Encoding.UTF8.GetByteCount(parts[1])}",
                "Connection: close", "Cache-Control: no-store", "X-Content-Type-Options: nosniff", "Content-Security-Policy: default-src 'none'",
            ],
            parts[0].Split("\r\n"));
        const string name = "Tom &amp; &lt;b&gt;Jo&lt;/b&gt;";
        Assert.Contains($"<h1>{name} cannot open here</h1>", parts[1]);
        Assert.Contains($"<p>{name} on this PC answers only the Windows account it runs under. If that is your account, open your browser "
            + "the usual way, not as administrator. A security or VPN program that passes your connections through itself can cause this too: "
            + "leave this PC's own address, 127.0.0.1, out of it.</p>", parts[1]);
        foreach (var never in new[] { "<b>", "<script", "health", "secret", "S-1-5", Environment.UserName, app.Address.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            Assert.DoesNotContain(never, parts[1], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A browser sends its whole request, a long cookie included, and reads only then. A close with any of it unread is a reset,
    /// which takes the page with it before it is read.
    /// </summary>
    [Fact]
    public async Task A_client_that_reads_only_after_its_whole_request_is_sent_still_gets_the_whole_page()
    {
        using var app = new ListeningApp("windows", Another);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            using var socket = await app.ConnectAsync();
            await socket.SendAsync(Encoding.ASCII.GetBytes("GET /budget HTTP/1.1\r\n"));
            await Task.Delay(100); // the page has been sent by now
            await socket.SendAsync(Encoding.ASCII.GetBytes("Cookie: a=" + new string('x', 16_000) + "\r\n"));
            await Task.Delay(100);
            await socket.SendAsync(Encoding.ASCII.GetBytes("Host: 127.0.0.1\r\n\r\n"));
            await Task.Delay(100);
            var said = await ListeningApp.ReadAsync(socket);
            Assert.StartsWith(Refused, said, StringComparison.Ordinal);
            Assert.EndsWith("</html>", said, StringComparison.Ordinal);
        }));
    }

    [Fact]
    public async Task An_ordinary_web_client_reads_the_page()
    {
        using var app = new ListeningApp("windows", Another);
        using var client = new HttpClient { BaseAddress = app.Address };

        for (var i = 0; i < 10; i++)
        {
            using var answer = await client.PostAsync("api/auth/login", new StringContent(new string('x', 20_000)));
            Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
            Assert.EndsWith("</html>", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_request_for_a_service_workers_script_is_judged_as_any_other_connection()
    {
        foreach (var (peers, expected) in new[] { (new FakePeers(), HttpStatusCode.OK), (Another, HttpStatusCode.Forbidden) })
        {
            using var app = new ListeningApp("windows", peers);
            using var client = new HttpClient { BaseAddress = app.Address, DefaultRequestHeaders = { { "Service-Worker", "script" } } };
            using var answer = await client.GetAsync("sw.js");
            Assert.Equal(expected, answer.StatusCode);
            Assert.Equal(expected == HttpStatusCode.OK, answer.Headers.Contains("Clear-Site-Data"));
        }
    }

    [Fact]
    public async Task A_refused_client_that_sends_nothing_is_let_go()
    {
        using var app = new ListeningApp("windows", Another);
        using var socket = await app.ConnectAsync();

        Assert.Equal("", await ListeningApp.ReadAsync(socket)); // reads to the close, so it was closed
    }

    [Theory]
    [InlineData(1, 100)] // a trickle, stopped by the time
    [InlineData(65_536, 0)] // a flood, stopped by the amount
    public async Task A_refused_client_that_never_reads_and_never_stops_sending_is_let_go(int bytes, int pauseMs)
    {
        using var app = new ListeningApp("windows", Another);
        using var socket = await app.ConnectAsync();
        using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(60)); // only a hang reaches it

        await Assert.ThrowsAsync<SocketException>(async () =>
        {
            while (true)
            {
                await socket.SendAsync(new byte[bytes], enough.Token);
                await Task.Delay(pauseMs, enough.Token);
            }
        });
    }

    /// <summary>With a thread each, the pool would have grown by about 400 before the next one was answered.</summary>
    [Fact]
    public async Task Many_refused_connections_held_at_once_keep_no_threads()
    {
        using var app = new ListeningApp("windows", Another, patience: TimeSpan.FromMinutes(10));
        var silent = new List<Socket>();
        try
        {
            var threads = ThreadPool.ThreadCount;
            for (var i = 0; i < 400; i++) silent.Add(await app.ConnectAsync());

            Assert.Equal(Refused, await app.AskAsync());
            Assert.All(silent, s => Assert.False(s.Poll(0, SelectMode.SelectRead))); // still held
            Assert.InRange(ThreadPool.ThreadCount - threads, int.MinValue, 200);
        }
        finally
        {
            silent.ForEach(s => s.Dispose());
        }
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
