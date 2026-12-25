using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;

namespace Budgeting.Api.SameAccount;

/// <summary>
/// What a refused connection is given (docs/SPEC.md 4.34 "This Windows account only"): one fixed page, the same bytes for
/// everyone, then the close. It is there for the person whose own browser was refused, so it says what to do. Nothing of the
/// request is looked at, and the page names no path, version, account or program. <paramref name="patience"/> bounds the whole
/// of it, and nothing waits on a thread.
/// </summary>
public sealed class RefusalPage(string appName, TimeSpan patience)
{
    /// <summary>Longest a refused connection is kept, whatever its client does.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>Most that is read from it: past any browser's request headers.</summary>
    private const long MostRead = 256 * 1024;

    private readonly byte[] _answer = Answer(WebUtility.HtmlEncode(appName));

    public async Task GiveAsync(ConnectionContext connection)
    {
        using var enough = new CancellationTokenSource(patience);
        try
        {
            // Kestrel's own end of the connection. Written to directly, because closing only the sending side has to follow
            // the last byte, and the pipe in front of it does not say when that has gone.
            if (connection.Features.Get<IConnectionSocketFeature>()?.Socket is not { } socket) return;

            // The first bytes are waited for: a browser opens connections ahead of need, and an answer to no request is dropped.
            var read = await ThrowAwayAsync(connection, enough.Token);
            if (read == 0) return;
            await socket.SendAsync(_answer, SocketFlags.None, enough.Token);
            socket.Shutdown(SocketShutdown.Send);

            // Windows answers a close with bytes unread, or bytes that arrive after it, by a reset, and a reset throws away the
            // page the client has not read yet. So the rest of the request is taken until the client closes.
            for (var all = read; all < MostRead; all += read)
            {
                read = await ThrowAwayAsync(connection, enough.Token);
                if (read == 0) return;
            }
        }
        catch (Exception)
        {
            // Out of time, or the client has gone. Either way it is closed now, and the refusal is already noted.
        }
    }

    /// <summary>Reads what has come and keeps none of it: how many bytes, or 0 when the client has finished sending.</summary>
    private static async Task<long> ThrowAwayAsync(ConnectionContext connection, CancellationToken enough)
    {
        var input = connection.Transport.Input;
        var result = await input.ReadAsync(enough);
        var bytes = result.Buffer.Length;
        input.AdvanceTo(result.Buffer.End);
        return bytes;
    }

    private static byte[] Answer(string name)
    {
        var page = Encoding.UTF8.GetBytes(
            "<!DOCTYPE html><html lang=\"en-AU\"><head><meta charset=\"utf-8\">"
            + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
            + $"<title>{name} cannot open here</title></head><body><h1>{name} cannot open here</h1>"
            + $"<p>{name} on this PC answers only the Windows account it runs under. If that is your account, open your browser "
            + "the usual way, not as administrator. A security or VPN program that passes your connections through itself can cause "
            + "this too: leave this PC's own address, 127.0.0.1, out of it.</p></body></html>");
        var head = Encoding.ASCII.GetBytes(
            "HTTP/1.1 403 Forbidden\r\n"
            + "Content-Type: text/html; charset=utf-8\r\n"
            + $"Content-Length: {page.Length}\r\n"
            + "Connection: close\r\n"
            + "Cache-Control: no-store\r\n"
            + "X-Content-Type-Options: nosniff\r\n"
            + "Content-Security-Policy: default-src 'none'\r\n\r\n");
        return [.. head, .. page];
    }
}
