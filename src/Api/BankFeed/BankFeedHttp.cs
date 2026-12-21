using System.Net;
using Budgeting.Api.Auth;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The only source of HTTP handlers for requests to openfeed (docs/SPEC.md 4.18). Production gets a handler that follows no
/// redirects, keeps no cookies, takes no proxy from the environment, and connects only to a public address (checked on the
/// address actually connected to, <see cref="OutboundHttp.IsPublicAddress"/>), so a token or assertion never goes anywhere
/// but the address it was made for, and a discovery document naming another endpoint cannot send one into the server's own
/// network. A singleton: <see cref="Client"/> is made once from <see cref="Create"/> and kept, so connections are pooled
/// rather than opened per request. Tests replace it with one whose <see cref="Create"/> returns <c>StubOpenfeed</c>.
/// </summary>
public class BankFeedHttpHandlerFactory : IDisposable
{
    private readonly Lazy<HttpClient> _client;

    public BankFeedHttpHandlerFactory() =>
        _client = new Lazy<HttpClient>(() => new HttpClient(Create(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan });

    /// <summary>The one client every openfeed request goes through; each request carries its own time limit.</summary>
    public HttpClient Client => _client.Value;

    public virtual HttpMessageHandler Create() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        // A kept connection is replaced now and then, so a change of address at openfeed is followed.
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        ConnectCallback = OutboundHttp.PublicOnlyConnectAsync,
    };

    public void Dispose()
    {
        if (_client.IsValueCreated) _client.Value.Dispose();
        GC.SuppressFinalize(this);
    }
}
