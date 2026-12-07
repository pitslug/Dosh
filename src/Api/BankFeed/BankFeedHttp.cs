using System.Net;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The only source of HTTP handlers for requests to openfeed (docs/SPEC.md 4.18). Production gets a plain handler that
/// follows no redirects, keeps no cookies and takes no proxy from the environment, so a token or assertion never goes
/// anywhere but the address it was made for. A singleton; tests replace it with one that returns <c>StubOpenfeed</c>.
/// </summary>
public class BankFeedHttpHandlerFactory
{
    public virtual HttpMessageHandler Create() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    };
}
