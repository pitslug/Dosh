using System.Net;

namespace Budgeting.Api.About;

/// <summary>
/// The only source of HTTP handlers for requests to GitHub (docs/SPEC.md 4.36): the release check's. Production gets a
/// plain handler that follows no redirects, keeps no cookies and takes no proxy from the environment. A singleton; the test
/// host replaces it with one that throws, so nothing in the repo ever reaches GitHub's API.
/// </summary>
public class GitHubHttpHandlerFactory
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
