using System.Net;
using Budgeting.Api.About;
using Budgeting.Api.Auth;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Tests.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The release check on a server (docs/SPEC.md 4.36): one minute after start, then every 24 hours, on the injected clock;
/// GitHub's newest full release, no token, the app name as the only user agent, an answer of at most 64 KiB, kept only when
/// its tag and address have the right shapes. A failure keeps the last answer and logs a fixed event. Each test starts its
/// own check on a clock it moves, against <see cref="StubGitHub"/>; nothing reaches GitHub. All values are invented. Not run in
/// parallel with other classes: the check's loop runs on the thread pool, which a full parallel run can starve.
/// </summary>
[Collection(UpdateCheckTests.Serial)]
public class UpdateCheckTests
{
    public const string Serial = "UpdateCheckTests, not in parallel";

    /// <summary>Only a hang reaches it: each wait gets its own, so slow earlier waits never shorten a later one.</summary>
    private static readonly TimeSpan HangBound = TimeSpan.FromMinutes(2);

    private const string AppName = "Household Budget";
    private const string Repository = "example/app";

    private sealed class Check : IAsyncDisposable
    {
        public StubGitHub GitHub { get; } = new();
        public RecordingLogs Logs { get; } = new();
        public LatestRelease Latest { get; } = new();
        public TimerClock Clock { get; } = new(DateTimeOffset.UtcNow);
        public UpdateCheckState State { get; }
        public UpdateCheck Service { get; }
        private readonly ILoggerFactory _loggers;

        public Check(InstallSettings? settings = null, string appName = AppName)
        {
            _loggers = LoggerFactory.Create(b => b.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
            State = new UpdateCheckState(Clock);
            Service = new UpdateCheck(new StubGitHubFactory(GitHub), settings ?? new InstallSettings(InstallKind.Server, true, Repository), Latest, Clock,
                Options.Create(new AuthSettings { AppName = appName }), _loggers, State);
        }

        public Task StartAsync() => Service.StartAsync(CancellationToken.None);

        /// <summary>Moves the clock to the next check and waits for it to finish.</summary>
        public async Task RunAsync(TimeSpan by)
        {
            Clock.Advance(by);
            using var hang = new CancellationTokenSource(HangBound);
            await Service.WaitForRunAsync(hang.Token);
        }

        public async ValueTask DisposeAsync()
        {
            using var stop = new CancellationTokenSource(HangBound);
            await Service.StopAsync(stop.Token);
            Service.Dispose();
            _loggers.Dispose();
        }
    }

    [Fact]
    public async Task No_request_before_one_minute_one_at_one_minute_and_the_next_only_after_24_hours()
    {
        await using var check = new Check();
        await check.StartAsync();

        check.Clock.Advance(UpdateCheck.FirstCheckAfter - TimeSpan.FromSeconds(1));
        Assert.Empty(check.GitHub.Requests);
        Assert.Null(check.Latest.Current);

        await check.RunAsync(TimeSpan.FromSeconds(1));
        Assert.Single(check.GitHub.Requests);
        Assert.Equal(("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1"), check.Latest.Current);

        check.GitHub.Answer = _ => StubGitHub.Json(StubGitHub.Release("1.0.2"));
        check.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.Single(check.GitHub.Requests);

        await check.RunAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, check.GitHub.Requests.Count);
        Assert.Equal(("1.0.2", "https://github.com/example/app/releases/tag/v1.0.2"), check.Latest.Current);
    }

    [Fact]
    public async Task It_asks_for_the_newest_full_release_with_no_token_and_the_app_name_as_the_only_user_agent()
    {
        await using var check = new Check();
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        var seen = Assert.Single(check.GitHub.Requests);
        Assert.Equal(HttpMethod.Get, seen.Method);
        // /releases/latest answers the newest full release: never a draft or a pre-release.
        Assert.Equal("https://api.github.com/repos/example/app/releases/latest", seen.Uri.AbsoluteUri);
        Assert.False(seen.Headers.ContainsKey("Authorization"));
        Assert.False(seen.Headers.ContainsKey("Cookie"));
        Assert.Equal(AppName, seen.Headers["User-Agent"]);
        Assert.Equal("application/vnd.github+json", seen.Headers["Accept"]);
        Assert.Equal(new[] { "Accept", "User-Agent" }, seen.Headers.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>A valid release body padded with spaces to exactly <paramref name="bytes"/>, so only its size can refuse it.</summary>
    private static string Padded(string version, int bytes)
    {
        var body = StubGitHub.Release(version);
        return body.Insert(1, new string(' ', bytes - body.Length));
    }

    public static TheoryData<string> Failures => new()
    {
        "over 64 KiB", "tag without v", "tag of two numbers", "tag of a test version", "tag with leading zero", "tag not a string",
        "address on another host", "address over http", "address on a look-alike host", "address in another repository", "address outside releases", "address over 300 characters", "lone surrogate in tag", "lone surrogate in address",
        "rate limited", "server error", "timeout", "no connection", "not JSON", "not an object", "no tag",
    };

    private static HttpResponseMessage FailureAnswer(string failure) => failure switch
    {
        "over 64 KiB" => StubGitHub.Json(Padded("1.0.2", UpdateCheck.MaxAnswerBytes + 1)),
        "tag without v" => StubGitHub.Json(StubGitHub.Release("1.0.2", tag: "1.0.2")),
        "tag of two numbers" => StubGitHub.Json(StubGitHub.Release("1.0", tag: "v1.0")),
        "tag of a test version" => StubGitHub.Json(StubGitHub.Release("1.0.2-test.4")),
        "tag with leading zero" => StubGitHub.Json(StubGitHub.Release("01.0.2")),
        "tag not a string" => StubGitHub.Json("{\"tag_name\":102,\"html_url\":\"https://github.com/example/app/releases/tag/v1.0.2\",\"body\":\"" + StubGitHub.BodyMarker + "\"}"),
        "address on another host" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: "https://evil.example/" + StubGitHub.BodyMarker)),
        "address over http" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: "http://github.com/example/app/releases/tag/v1.0.2")),
        "address on a look-alike host" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: "https://github.com.evil.example/x")),
        "address in another repository" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: "https://github.com/evil-owner/app/releases/tag/v1.0.2")),
        "address outside releases" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: "https://github.com/example/app/evil/v1.0.2")),
        "address over 300 characters" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: LongAddress(301))),
        "lone surrogate in tag" => StubGitHub.Json(StubGitHub.Release("1.0.2", tag: "v1.0.2" + LoneSurrogate)),
        "lone surrogate in address" => StubGitHub.Json(StubGitHub.Release("1.0.2", url: "https://github.com/x" + LoneSurrogate)),
        "rate limited" => StubGitHub.Json("{\"message\":\"API rate limit exceeded " + StubGitHub.BodyMarker + "\"}", HttpStatusCode.Forbidden),
        "server error" => StubGitHub.Json(StubGitHub.Release("1.0.2"), HttpStatusCode.BadGateway),
        "timeout" => throw new TaskCanceledException("Timed out " + StubGitHub.BodyMarker, new TimeoutException()),
        "no connection" => throw new HttpRequestException("No route " + StubGitHub.BodyMarker),
        "not JSON" => StubGitHub.Json("<html>" + StubGitHub.BodyMarker + "</html>"),
        "not an object" => StubGitHub.Json("[\"" + StubGitHub.BodyMarker + "\"]"),
        "no tag" => StubGitHub.Json("{\"html_url\":\"https://github.com/example/app/releases/tag/v1.0.2\",\"body\":\"" + StubGitHub.BodyMarker + "\"}"),
        _ => throw new ArgumentOutOfRangeException(nameof(failure)),
    };

    /// <summary>A JSON escape for a lone high surrogate: <c>GetString</c> throws <c>InvalidOperationException</c> on it.</summary>
    private static readonly string LoneSurrogate = new string((char)92, 1) + "ud800";

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failure_keeps_the_last_answer_and_logs_only_a_fixed_event(string failure)
    {
        await using var check = new Check();
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);
        Assert.Equal("1.0.1", check.Latest.Current?.Version);

        check.GitHub.Answer = _ => FailureAnswer(failure);
        await check.RunAsync(UpdateCheck.Every);

        Assert.Equal(2, check.GitHub.Requests.Count);
        Assert.Equal(("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1"), check.Latest.Current);
        var logged = check.Logs.Records.Where(r => r.Category == UpdateCheck.Category).ToList();
        var failed = Assert.Single(logged);
        Assert.Equal(LogLevel.Debug, failed.Level);
        Assert.StartsWith("Update check failed", failed.Text, StringComparison.Ordinal);
        Assert.Null(failed.Exception);
        Assert.DoesNotContain(StubGitHub.BodyMarker, check.Logs.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", check.Logs.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rate_limit_is_logged_with_its_status_and_a_timeout_by_its_type_name()
    {
        await using var check = new Check();
        await check.StartAsync();
        check.GitHub.Answer = _ => FailureAnswer("rate limited");
        await check.RunAsync(UpdateCheck.FirstCheckAfter);
        check.GitHub.Answer = _ => FailureAnswer("timeout");
        await check.RunAsync(UpdateCheck.Every);

        var failed = check.Logs.Records.Where(r => r.Category == UpdateCheck.Category).ToList();
        Assert.Equal(2, failed.Count);
        Assert.Equal(403, Convert.ToInt32(failed[0]["Status"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("TaskCanceledException", failed[1]["FailureType"]);
        Assert.Null(check.Latest.Current);
    }

    [Fact]
    public async Task An_answer_of_exactly_64_KiB_is_read()
    {
        await using var check = new Check();
        check.GitHub.Answer = _ => StubGitHub.Json(Padded("1.0.3", UpdateCheck.MaxAnswerBytes));
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        Assert.Equal("1.0.3", check.Latest.Current?.Version);
    }

    [Fact]
    public async Task A_check_never_waits_for_the_synchronisation_context_it_was_started_on()
    {
        await using var check = new Check();
        var original = SynchronizationContext.Current;
        Task started;
        SynchronizationContext.SetSynchronizationContext(new NeverRunsContext());
        try
        {
            started = check.StartAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
        await started;
        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        Assert.Equal("1.0.1", check.Latest.Current?.Version);
    }

    [Theory]
    [InlineData(InstallKind.Server, false)]
    [InlineData(InstallKind.Windows, true)]
    public async Task A_check_that_is_off_or_on_windows_makes_no_request_even_when_started(InstallKind kind, bool on)
    {
        await using var check = new Check(new InstallSettings(kind, on, Repository));
        await check.StartAsync();
        check.Clock.Advance(UpdateCheck.FirstCheckAfter);
        check.Clock.Advance(UpdateCheck.Every);
        // Nothing to wait for: had a check started, the stub would record its request at once; give it a moment to show.
        Assert.False(await check.GitHub.Reached.WaitAsync(TimeSpan.FromMilliseconds(200)));
        Assert.Empty(check.GitHub.Requests);
    }

    private static List<Type?> HostedServices(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build();
        var services = new ServiceCollection();
        new AboutFeature().AddServices(services, configuration);
        return services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType).ToList();
    }

    [Fact]
    public void The_check_is_a_hosted_service_on_a_server_by_default()
    {
        Assert.Contains(typeof(UpdateCheck), HostedServices());
        Assert.Contains(typeof(UpdateCheck), HostedServices(("INSTALL_KIND", "server"), ("UPDATE_CHECK", "on")));
    }

    [Theory]
    [InlineData("UPDATE_CHECK", "off")]
    [InlineData("INSTALL_KIND", "windows")]
    [InlineData("INSTALL_KIND", "wombat")]
    public void Update_check_off_or_the_windows_app_registers_no_check(string key, string value) =>
        Assert.DoesNotContain(typeof(UpdateCheck), HostedServices((key, value)));

    [Fact]
    public async Task The_test_host_runs_no_check_and_reaches_no_github_even_with_the_check_on()
    {
        await using var host = new TestHost { Settings = { ["INSTALL_KIND"] = "server", ["UPDATE_CHECK"] = "on" } };
        _ = host.CreateClient();

        Assert.DoesNotContain(host.Services.GetServices<IHostedService>(), s => s is UpdateCheck);
        Assert.IsType<NoGitHubFactory>(host.Services.GetRequiredService<GitHubHttpHandlerFactory>());
    }

    /// <summary>A release page address in the right repository, padded to exactly <paramref name="length"/> characters.</summary>
    private static string LongAddress(int length)
    {
        const string start = "https://github.com/example/app/releases/tag/v1.0.2?";
        return start + new string('x', length - start.Length);
    }

    [Fact]
    public void The_check_waits_one_minute_after_start_and_24_hours_between_checks()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), UpdateCheck.FirstCheckAfter);
        Assert.Equal(TimeSpan.FromHours(24), UpdateCheck.Every);
    }

    [Fact]
    public async Task An_address_of_exactly_300_characters_in_the_repository_with_its_case_changed_is_kept()
    {
        await using var check = new Check();
        var address = LongAddress(300).Replace("example/app", "Example/App", StringComparison.Ordinal);
        check.GitHub.Answer = _ => StubGitHub.Json(StubGitHub.Release("1.0.3", url: address));
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        Assert.Equal(("1.0.3", address), check.Latest.Current);
    }

    [Fact]
    public async Task A_body_that_stalls_after_the_headers_ends_the_check_as_a_failure_within_the_timeout_and_the_next_check_runs()
    {
        await using var check = new Check();
        check.Service.RequestTimeout = TimeSpan.FromMilliseconds(300);
        check.GitHub.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) };
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        var failed = Assert.Single(check.Logs.Records.Where(r => r.Category == UpdateCheck.Category));
        Assert.StartsWith("Update check failed", failed.Text, StringComparison.Ordinal);
        Assert.Null(check.Latest.Current);

        check.GitHub.Answer = _ => StubGitHub.Json(StubGitHub.Release("1.0.4"));
        await check.RunAsync(UpdateCheck.Every);
        Assert.Equal("1.0.4", check.Latest.Current?.Version);
    }

    /// <summary>A body that never sends a byte: every read waits until it is cancelled.</summary>
    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read asynchronously.");
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("Caf\u00e9 Budget", "Caf Budget")]
    [InlineData("\u00e9\u00e9\u00e9", "Dosh")]
    [InlineData("Home-Budget_2.0", "Home-Budget_2.0")]
    [InlineData("Budget/1 (x)", "Budget1 x")]
    public async Task The_user_agent_is_the_app_name_kept_to_plain_ascii_and_the_default_name_when_nothing_is_left(string appName, string sent)
    {
        await using var check = new Check(appName: appName);
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        Assert.Equal(sent, Assert.Single(check.GitHub.Requests).Headers["User-Agent"]);
        Assert.Equal("1.0.1", check.Latest.Current?.Version);
    }

    // Check for updates from the web page (docs/SPEC.md 4.36, owner 19 December 2026): a press asks the check to run now,
    // at most once a minute, and every check records when it ended and whether it read an answer.

    [Fact]
    public async Task A_press_runs_a_check_at_once_without_waiting_for_the_timer_and_records_when_it_ended()
    {
        await using var check = new Check();
        await check.StartAsync();

        var (since, started) = check.State.Ask();
        using (var hang = new CancellationTokenSource(HangBound)) await check.Service.WaitForRunAsync(hang.Token);

        Assert.True(started);
        Assert.Single(check.GitHub.Requests);
        Assert.Equal(("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1"), check.Latest.Current);
        var last = check.State.Last;
        Assert.NotNull(last);
        Assert.True(last.Value.Succeeded);
        // The clock did not move: the end is the press's moment and a millisecond, never at or before it.
        Assert.Equal(since.AddMilliseconds(1), last.Value.At);

        // The timer's own check still comes at its time.
        await check.RunAsync(UpdateCheck.FirstCheckAfter);
        Assert.Equal(2, check.GitHub.Requests.Count);
    }

    [Fact]
    public async Task A_check_that_fails_is_recorded_as_failed()
    {
        await using var check = new Check();
        check.GitHub.Answer = _ => StubGitHub.Json("{}", HttpStatusCode.BadGateway);
        await check.StartAsync();

        await check.RunAsync(UpdateCheck.FirstCheckAfter);

        Assert.False(check.State.Last?.Succeeded);
    }

    // Review, 19 December 2026 (advisory 2): a press and the timer due together are one request, whichever the loop sees first.
    [Fact]
    public async Task A_press_and_the_timer_due_together_ask_github_once()
    {
        await using var check = new Check();
        await check.StartAsync();
        check.Clock.Advance(UpdateCheck.FirstCheckAfter - TimeSpan.FromSeconds(1));

        Assert.True(check.State.Ask().Started);
        check.Clock.Advance(TimeSpan.FromSeconds(1));
        using (var hang = new CancellationTokenSource(HangBound)) await check.Service.WaitForRunAsync(hang.Token);
        // A second request, if one were made, follows at once on the loop's own thread; this only bounds the wait for it.
        using (var settle = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
        {
            try { await check.Service.WaitForRunAsync(settle.Token); } catch (OperationCanceledException) { }
        }
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        Assert.Single(check.GitHub.Requests);
    }

    [Fact]
    public async Task A_press_within_a_minute_of_the_last_check_starting_asks_github_nothing_more()
    {
        await using var check = new Check();
        await check.StartAsync();
        await check.RunAsync(UpdateCheck.FirstCheckAfter);
        var scheduledAt = UpdateCheckState.Moment(check.Clock.GetUtcNow());

        check.Clock.Advance(UpdateCheckState.MinimumGap - TimeSpan.FromSeconds(1));
        var (since, started) = check.State.Ask();

        Assert.False(started);
        Assert.Equal(scheduledAt, since);
        Assert.Single(check.GitHub.Requests);

        check.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(check.State.Ask().Started);
        using (var hang = new CancellationTokenSource(HangBound)) await check.Service.WaitForRunAsync(hang.Token);
        Assert.Equal(2, check.GitHub.Requests.Count);
    }
}

[CollectionDefinition(UpdateCheckTests.Serial, DisableParallelization = true)]
public sealed class UpdateCheckSerialCollection;
