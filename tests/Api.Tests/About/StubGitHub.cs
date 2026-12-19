using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Budgeting.Api.About;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// Stands in for GitHub's API (docs/SPEC.md 4.36). Every request the update check makes lands here, so no test reaches the
/// network. Records each request and answers from <see cref="Answer"/> (by default a full release, <see cref="Release"/>).
/// All values are invented.
/// </summary>
public sealed class StubGitHub : HttpMessageHandler
{
    /// <summary>A marker in every body the stub answers, so a test can show no body reached the log.</summary>
    public const string BodyMarker = "invented-github-body-5c3e";

    public sealed record Seen(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers);

    public ConcurrentQueue<Seen> Requests { get; } = new();

    /// <summary>Completes once per request, after it is recorded and before it is answered.</summary>
    public SemaphoreSlim Reached { get; } = new(0);

    /// <summary>The next answer: a function of the request, so a test may throw, as a failed connection or a timeout does.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => Json(Release("1.0.1"));

    /// <summary>The body of a full release, as <c>/releases/latest</c> answers it (the fields read and a few others).</summary>
    public static string Release(string version, string? tag = null, string? url = null) =>
        "{\"url\":\"https://api.github.com/repos/example/app/releases/1\",\"tag_name\":\"" + (tag ?? "v" + version) + "\"," +
        "\"html_url\":\"" + (url ?? "https://github.com/example/app/releases/tag/v" + version) + "\",\"draft\":false,\"prerelease\":false," +
        "\"name\":\"" + BodyMarker + "\",\"body\":\"" + BodyMarker + "\"}";

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // As sent: the raw values, not the parsed ones (which split a user agent at its spaces).
        var headers = request.Headers.NonValidated.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        Requests.Enqueue(new Seen(request.Method, request.RequestUri!, headers));
        Reached.Release();
        return Task.FromResult(Answer(request));
    }
}

/// <summary>Hands out <see cref="StubGitHub"/> in place of a real handler.</summary>
public sealed class StubGitHubFactory(StubGitHub stub) : GitHubHttpHandlerFactory
{
    public override HttpMessageHandler Create() => stub;
}

/// <summary>The test host's factory: a request to GitHub fails the test that made it (docs/SPEC.md 4.36).</summary>
internal sealed class NoGitHubFactory : GitHubHttpHandlerFactory
{
    public override HttpMessageHandler Create() => new Refusing();

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A test tried to reach GitHub without StubGitHub.");
    }
}

/// <summary>A running version fixed for a test (the test build's own is <c>0.0.0-dev</c>, below every release).</summary>
public sealed class FixedVersion(string value) : RunningVersion
{
    public override string Value => value;
}
