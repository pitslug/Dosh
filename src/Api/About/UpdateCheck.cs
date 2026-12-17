using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Logging;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.About;

/// <summary>
/// The release check on a server (docs/SPEC.md 4.36): <see cref="FirstCheckAfter"/> after start-up and every
/// <see cref="Every"/> after each check ends, on the injected <see cref="TimeProvider"/>, it asks GitHub for the newest full
/// release (<c>/releases/latest</c>: never a draft or a pre-release) with no token and the app name as the only user agent.
/// The answer is read into a buffer of <see cref="MaxAnswerBytes"/> plus one byte (over that is a failure); only
/// <c>tag_name</c> and <c>html_url</c> are read, through readers that cannot throw, and kept (in <see cref="LatestRelease"/>)
/// only when the tag is <c>v</c> and a release version and the address starts <c>https://github.com/</c>. A failure of any
/// kind keeps the last answer and logs a fixed Debug event with the status or the exception's type name, never a body.
/// Registered only for a server with the check on (<see cref="AboutFeature"/>), and checks again before it asks; the test
/// host removes it. Nothing about the budget, the people or the instance is sent.
/// </summary>
public sealed class UpdateCheck(GitHubHttpHandlerFactory handlers, InstallSettings install, LatestRelease latest, TimeProvider time,
    IOptions<AuthSettings> auth, ILoggerFactory loggers) : BackgroundService
{
    public const string Category = AppEvents.UpdateCategory;
    public const int MaxAnswerBytes = 64 * 1024;
    public static readonly TimeSpan FirstCheckAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private const string GitHubPages = "https://github.com/";

    private readonly ILogger _logger = loggers.CreateLogger(Category);
    private readonly SemaphoreSlim _ran = new(0);

    /// <summary>For tests: completes once per finished check, after the wait for the next one has begun.</summary>
    internal Task WaitForRunAsync(CancellationToken ct) => _ran.WaitAsync(ct);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!install.ChecksForUpdates) return Task.CompletedTask;
        // The first wait starts here, before start-up returns, so it counts from start-up. The loop runs on the thread pool,
        // never on the starting thread's synchronisation context (AGENTS.md, hosted services).
        var first = Task.Delay(FirstCheckAfter, time, stoppingToken);
        return Task.Run(() => LoopAsync(first, stoppingToken), CancellationToken.None);
    }

    private async Task LoopAsync(Task first, CancellationToken stoppingToken)
    {
        using var client = new HttpClient(handlers.Create(), disposeHandler: true) { Timeout = RequestTimeout };
        var wait = first;
        while (true)
        {
            try
            {
                await wait;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await CheckOnceAsync(client, stoppingToken);
            if (stoppingToken.IsCancellationRequested) return;
            wait = Task.Delay(Every, time, stoppingToken);
            _ran.Release();
        }
    }

    private async Task CheckOnceAsync(HttpClient client, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + install.Repository + "/releases/latest");
            request.Headers.TryAddWithoutValidation("User-Agent", auth.Value.AppName);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                AppEvents.UpdateCheckFailed(_logger, (int)response.StatusCode, null);
                return;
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
                return;
            }

            if (Release(buffer.AsMemory(0, read)) is not { } release)
            {
                AppEvents.UpdateCheckFailed(_logger, (int)response.StatusCode, "Unreadable");
                return;
            }
            latest.Set(release.Version, release.Url);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            AppEvents.UpdateCheckFailed(_logger, null, e.GetType().Name);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Stopping: nothing to log, and nothing may reach the host, which would log the exception's message.
        }
    }

    /// <summary>The release's version and page from GitHub's answer, or null when either is missing or of another shape.</summary>
    internal static (string Version, string Url)? Release(ReadOnlyMemory<byte> body)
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
            if (!url.StartsWith(GitHubPages, StringComparison.Ordinal)) return null;
            return (tagText[1..], url);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // GetString throws InvalidOperationException, not JsonException, on a lone surrogate escape (AGENTS.md).
            return null;
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _ran.Dispose();
    }
}
