using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Logging;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.About;

/// <summary>
/// The release check on a server (docs/SPEC.md 4.36): <see cref="FirstCheckAfter"/> after start-up and every
/// <see cref="Every"/> after each check ends, on the injected <see cref="TimeProvider"/>, it asks GitHub for the newest full
/// release (<c>/releases/latest</c>: never a draft or a pre-release) with no token and the app name as the only user agent;
/// a press of Check for updates (<see cref="UpdateCheckState.Ask"/>, at most once a minute) runs one at once, leaving the
/// timer where it is. Every check that ends records when and whether it read an answer (<see cref="UpdateCheckState.Ended"/>).
/// The answer is read into a buffer of <see cref="MaxAnswerBytes"/> plus one byte (over that is a failure); only
/// <c>tag_name</c> and <c>html_url</c> are read, through readers that cannot throw, and kept (in <see cref="LatestRelease"/>)
/// only when the tag is <c>v</c> and a release version and the address is a release page of the repository (at most 300
/// characters). One deadline covers the send and the body. The user agent is the app name kept to plain ASCII. A failure of any
/// kind keeps the last answer and logs a fixed Debug event with the status or the exception's type name, never a body.
/// Registered only for a server with the check on (<see cref="AboutFeature"/>), and checks again before it asks; the test
/// host removes it. Nothing about the budget, the people or the instance is sent.
/// </summary>
public sealed class UpdateCheck(GitHubHttpHandlerFactory handlers, InstallSettings install, LatestRelease latest, TimeProvider time,
    IOptions<AuthSettings> auth, ILoggerFactory loggers, UpdateCheckState state) : BackgroundService
{
    public const string Category = AppEvents.UpdateCategory;
    public const int MaxAnswerBytes = 64 * 1024;
    public static readonly TimeSpan FirstCheckAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);
    /// <summary>How long one request may take, headers and body together. Tests shorten it.</summary>
    internal TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    private const string GitHubPages = "https://github.com/";
    public const int MaxAddressLength = 300;

    private readonly ILogger _logger = loggers.CreateLogger(Category);
    private readonly UpdateCheckState _state = state;
    // Only tests wait on it (WaitForRunAsync): a check's end is otherwise observable only as a change that may not happen.
    private readonly SemaphoreSlim _ran = new(0);
    private Task? _first;

    /// <summary>For tests: completes once per turn (a check finished, or the timer's left out), after the next wait has begun.</summary>
    internal Task WaitForRunAsync(CancellationToken ct) => _ran.WaitAsync(ct);

    /// <summary>
    /// The first wait starts here, before start-up returns, so it counts from start-up: the framework runs all of
    /// <see cref="ExecuteAsync"/> on the thread pool, at some moment after that (AGENTS.md, hosted services).
    /// </summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (install.ChecksForUpdates) _first = Task.Delay(FirstCheckAfter, time, CancellationToken.None);
        return base.StartAsync(cancellationToken);
    }

    // Task.Run as well as the framework's own: the loop never runs on the starting thread's synchronisation context.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => _first is not { } first ? Task.CompletedTask
        : Task.Run(() => LoopAsync(first.WaitAsync(stoppingToken), stoppingToken), CancellationToken.None);

    private async Task LoopAsync(Task first, CancellationToken stoppingToken)
    {
        // The client's own timeout ends once the headers arrive; CheckOnceAsync bounds the body too.
        using var client = new HttpClient(handlers.Create(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        var wait = first;
        while (true)
        {
            await Task.WhenAny(wait, _state.Asked);
            if (stoppingToken.IsCancellationRequested) return;
            // Woken by the timer, a press (docs/SPEC.md 4.36), or both: one check serves whatever woke it. A press leaves the
            // timer where it is; the timer's own check is left out when one began within a minute.
            var timerDue = wait.IsCompleted;
            if (_state.Starting())
            {
                var succeeded = await CheckOnceAsync(client, stoppingToken);
                if (stoppingToken.IsCancellationRequested) return;
                _state.Ended(succeeded);
            }
            if (timerDue) wait = Task.Delay(Every, time, stoppingToken);
            _ran.Release();
        }
    }

    /// <summary>One check; true when GitHub's answer was read and kept.</summary>
    private async Task<bool> CheckOnceAsync(HttpClient client, CancellationToken stopping)
    {
        try
        {
            // One deadline over the send and the body read: a body that stalls after its headers ends as a failure.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            deadline.CancelAfter(RequestTimeout);
            var ct = deadline.Token;
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + install.Repository + "/releases/latest");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent(auth.Value.AppName));
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                AppEvents.UpdateCheckFailed(_logger, (int)response.StatusCode, null);
                return false;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[MaxAnswerBytes + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
                if (n == 0) break;
                read += n;
            }
            if (read > MaxAnswerBytes)
            {
                AppEvents.UpdateCheckFailed(_logger, (int)response.StatusCode, "TooLarge");
                return false;
            }

            if (Release(buffer.AsMemory(0, read), install.Repository) is not { } release)
            {
                AppEvents.UpdateCheckFailed(_logger, (int)response.StatusCode, "Unreadable");
                return false;
            }
            latest.Set(release.Version, release.Url);
            return true;
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            AppEvents.UpdateCheckFailed(_logger, null, e.GetType().Name);
            return false;
        }
        catch (Exception) when (stopping.IsCancellationRequested)
        {
            // Stopping: nothing to log, and nothing may reach the host, which would log the exception's message.
            return false;
        }
    }

    /// <summary>
    /// The app name as a header value: only ASCII letters, digits, spaces, '-', '_' and '.' (the handler refuses anything
    /// outside ASCII), trimmed; the default app name when nothing is left.
    /// </summary>
    internal static string UserAgent(string appName)
    {
        var kept = new string(appName.Where(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '-' or '_' or '.').ToArray()).Trim();
        return kept.Length > 0 ? kept : AuthSettings.DefaultAppName;
    }

    /// <summary>
    /// The release's version and page from GitHub's answer, or null when either is missing or of another shape. The page
    /// must be under <c>https://github.com/&lt;repository&gt;/releases/</c> (the repository's case ignored) and at most
    /// <see cref="MaxAddressLength"/> characters.
    /// </summary>
    internal static (string Version, string Url)? Release(ReadOnlyMemory<byte> body, string repository)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("html_url", out var page) || page.ValueKind != JsonValueKind.String) return null;
            var tagText = tag.GetString();
            var url = page.GetString();
            if (tagText is null || url is null || !tagText.StartsWith('v') || !ReleaseVersions.IsRelease(tagText[1..])) return null;
            if (!IsReleasePage(url, repository)) return null;
            return (tagText[1..], url);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // GetString throws InvalidOperationException, not JsonException, on a lone surrogate escape (AGENTS.md).
            return null;
        }
    }

    private static bool IsReleasePage(string url, string repository)
    {
        const string releases = "/releases/";
        if (url.Length > MaxAddressLength || !url.StartsWith(GitHubPages, StringComparison.Ordinal)) return false;
        var rest = url.AsSpan(GitHubPages.Length);
        return rest.Length > repository.Length
            && rest[..repository.Length].Equals(repository, StringComparison.OrdinalIgnoreCase)
            && rest[repository.Length..].StartsWith(releases, StringComparison.Ordinal);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ran.Dispose();
    }
}
