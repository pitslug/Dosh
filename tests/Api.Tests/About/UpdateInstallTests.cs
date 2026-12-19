using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.About;
using Budgeting.Api.Tests.Budgets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.About;

/// <summary>A tray to ask, as the test says: there or not, and its answer (none, checking, or taken with a version). Counts the requests.</summary>
public sealed class FakeUpdateSignal : IUpdateSignal
{
    public bool Available { get; set; } = true;

    public TrayAnswer? Answer { get; set; } = TrayAnswer.Taken("1.0.1");

    public int Asks => asks;

    /// <summary>The most asks under way at one moment.</summary>
    public int MostAtOnce { get; private set; }

    /// <summary>
    /// When set, the first ask waits for this before it answers, whatever becomes of the request meanwhile: once asked, the
    /// exchange runs to its end, as the real signal's does. Set before the first request.
    /// </summary>
    public Task? HoldFirstAsk { get; set; }

    /// <summary>Done when the first ask has begun.</summary>
    public Task FirstAsked => firstAsked.Task;

    /// <summary>Done when a second ask has begun.</summary>
    public Task SecondAsk => secondAsk.Task;

    /// <summary>Done when the first ask's request has been cancelled (its caller has gone) while it was asked.</summary>
    public Task FirstCancelled => firstCancelled.Task;

    private int asks;
    private int atOnce;
    private readonly object sync = new();
    private readonly TaskCompletionSource firstAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource secondAsk = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource firstCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<TrayAnswer?> AskAsync(CancellationToken cancellationToken)
    {
        // A request already cancelled asks nothing, as the real signal.
        if (cancellationToken.IsCancellationRequested) return null;
        var asked = Interlocked.Increment(ref asks);
        var now = Interlocked.Increment(ref atOnce);
        lock (sync) MostAtOnce = Math.Max(MostAtOnce, now);
        if (asked == 1) firstAsked.TrySetResult();
        if (asked >= 2) secondAsk.TrySetResult();
        using var seen = asked == 1 ? cancellationToken.Register(() => firstCancelled.TrySetResult()) : default;
        if (HoldFirstAsk is { } hold && asked == 1) await hold;
        Interlocked.Decrement(ref atOnce);
        return Available ? Answer : null;
    }
}

/// <summary>Collects every log line and says when one naming Install's request line has been written.</summary>
internal sealed class InstallLogs : ILoggerProvider
{
    public System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Text)> Lines { get; } = new();

    private readonly TaskCompletionSource<(LogLevel Level, string Text)> requestLine = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The first request log line for <c>POST /api/update/install</c> with status 499.</summary>
    public Task<(LogLevel Level, string Text)> GoneLine => requestLine.Task;

    private readonly List<(string Text, TaskCompletionSource Seen)> waits = new();

    /// <summary>Done once a line starting with <paramref name="text"/> has been written (before or after the call).</summary>
    public Task Written(string text)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (waits)
        {
            if (Lines.Any(l => l.Text.StartsWith(text, StringComparison.Ordinal))) seen.TrySetResult();
            else waits.Add((text, seen));
        }
        return seen.Task;
    }

    private void Wrote(string text)
    {
        lock (waits)
            foreach (var (wanted, seen) in waits)
                if (text.StartsWith(wanted, StringComparison.Ordinal)) seen.TrySetResult();
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose() { }

    private sealed class Logger(InstallLogs owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            lock (owner.waits) owner.Lines.Enqueue((logLevel, text));
            owner.Wrote(text);
            if (text.Contains("/api/update/install 499", StringComparison.Ordinal)) owner.requestLine.TrySetResult((logLevel, text));
        }
    }
}

/// <summary>
/// Install from the web page (docs/SPEC.md 4.36): the version read's <c>canInstall</c>, and <c>POST /api/update/install</c>,
/// which on Windows, with an update ready, signals the tray's update event and answers 202. Only an administrator may.
/// Each host runs as <c>1.0.0</c>; the tray is a <see cref="FakeUpdateSignal"/>. All values are invented.
/// </summary>
public sealed class UpdateInstallTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "update-install-" + Guid.NewGuid().ToString("N"));

    public UpdateInstallTests() => Directory.CreateDirectory(_dataDir);

    public void Dispose()
    {
        try { Directory.Delete(_dataDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private TestHost Host(string kind, FakeUpdateSignal signal, bool testAuth = true)
    {
        var host = new TestHost { UseTestAuth = testAuth, Running = new FixedVersion("1.0.0"), UpdateSignal = signal };
        host.Settings["INSTALL_KIND"] = kind;
        host.Settings["UPDATE_REPOSITORY"] = "example/app";
        host.Settings["DATA_DIR"] = _dataDir;
        return host;
    }

    private void UpdateReady(string version = "1.0.1") =>
        File.WriteAllText(Path.Combine(_dataDir, "update.json"), "{\"version\":\"" + version + "\"}", new UTF8Encoding(false));

    private static async Task<bool> CanInstallAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("canInstall").GetBoolean();
    }

    private static async Task<(HttpStatusCode Status, JsonElement? Body)> InstallAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/update/install", null);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? null : JsonDocument.Parse(text).RootElement);
    }

    [Fact]
    public async Task On_windows_with_an_update_ready_an_administrator_may_install()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("windows", signal);
        UpdateReady();

        Assert.True(await CanInstallAsync(host.CreateClient()));
    }

    [Fact]
    public async Task On_windows_with_no_update_ready_nobody_may_install()
    {
        await using var host = Host("windows", new FakeUpdateSignal());

        Assert.False(await CanInstallAsync(host.CreateClient()));
    }

    [Fact]
    public async Task On_windows_an_update_no_newer_than_the_running_one_cannot_be_installed()
    {
        await using var host = Host("windows", new FakeUpdateSignal());
        UpdateReady("1.0.0");

        Assert.False(await CanInstallAsync(host.CreateClient()));
    }

    [Fact]
    public async Task A_member_who_is_not_an_administrator_may_not_install()
    {
        await using var host = Host("windows", new FakeUpdateSignal());
        UpdateReady();
        _ = host.CreateClient();
        var member = await BudgetKit.AddUserAsync(host.Services, BudgetKit.Name("member"));

        Assert.False(await CanInstallAsync(TestHost.As(host.CreateClient(), member)));
    }

    [Fact]
    public async Task With_no_tray_to_ask_nobody_may_install()
    {
        await using var host = Host("windows", new FakeUpdateSignal { Available = false });
        UpdateReady();

        Assert.False(await CanInstallAsync(host.CreateClient()));
    }

    [Fact]
    public async Task On_a_server_nobody_may_install_even_with_a_newer_release()
    {
        await using var host = Host("server", new FakeUpdateSignal());
        _ = host.CreateClient();
        host.Services.GetRequiredService<LatestRelease>().Set("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1");
        UpdateReady();

        Assert.False(await CanInstallAsync(host.CreateClient()));
    }

    [Fact]
    public async Task Install_signals_the_tray_once_and_answers_202_with_the_version_the_tray_installs()
    {
        // The tray's answer is the one authority on the version: here newer than the update.json the read saw.
        var signal = new FakeUpdateSignal { Answer = TrayAnswer.Taken("1.0.2") };
        await using var host = Host("windows", signal);
        UpdateReady("1.0.1");

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Accepted, status);
        // Every fact the page judges on, stated by the process that owns it: the server's own version, and the tray's.
        Assert.Equal(new[] { "from", "version" }, body!.Value.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("1.0.0", body.Value.GetProperty("from").GetString());
        Assert.Equal("1.0.2", body.Value.GetProperty("version").GetString());
        Assert.Equal(1, signal.Asks);
    }

    /// <summary>A test's own bound on one wait: long enough that only a hang reaches it.</summary>
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    // One ask at a time: two Installs pressed together never ask the tray at once (third review, 19 December 2026). The first
    // ask is held until the second request waits its turn at the gate, or asks the tray itself; a passing run ends on the
    // first of those, never on a bound.
    [Fact]
    public async Task Two_installs_at_once_ask_the_tray_one_after_the_other()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("windows", signal);
        UpdateReady();
        var client = host.CreateClient();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Services.GetRequiredService<UpdateAskGate>().Waiting = () => waiting.TrySetResult();
        signal.HoldFirstAsk = Task.WhenAny(signal.SecondAsk, waiting.Task);

        var results = await Task.WhenAll(InstallAsync(client), InstallAsync(client)).WaitAsync(Bound);

        Assert.All(results, r => Assert.Equal(HttpStatusCode.Accepted, r.Status));
        Assert.Equal(2, signal.Asks);
        Assert.Equal(1, signal.MostAtOnce);
    }

    // A person who leaves while their Install waits its turn (another's ask under way) is no failure: the request ends
    // quietly, 499 in the request log at Information, never a 500 or an Error event, and asks nothing of the tray.
    [Fact]
    public async Task An_install_whose_caller_leaves_while_it_waits_its_turn_ends_quietly_and_asks_nothing()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signal = new FakeUpdateSignal { HoldFirstAsk = release.Task };
        var logs = new InstallLogs();
        await using var host = Host("windows", signal);
        UpdateReady();
        await using var factory = host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var client = factory.CreateClient();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Services.GetRequiredService<UpdateAskGate>().Waiting = () => waiting.TrySetResult();
        try
        {
            var first = InstallAsync(client);
            await signal.FirstAsked.WaitAsync(Bound);
            using var leaving = new CancellationTokenSource();
            var second = client.PostAsync("/api/update/install", null, leaving.Token);
            await waiting.Task.WaitAsync(Bound);
            leaving.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Bound));

            var line = await logs.GoneLine.WaitAsync(Bound);
            release.SetResult();
            var (status, _) = await first.WaitAsync(Bound);

            Assert.Equal(LogLevel.Information, line.Level);
            Assert.Equal(HttpStatusCode.Accepted, status);
            Assert.Equal(1, signal.Asks);
            Assert.DoesNotContain(logs.Lines, l => l.Level >= LogLevel.Error);
        }
        finally { release.TrySetResult(); }
    }

    // A person who leaves while the tray is asked is answered 499 once the exchange ends (within the wait), with no event
    // saying the tray did not take it. The ask is not withdrawn: when the tray takes it the event is written, before the
    // request ends, so the log says why the app restarted and nothing runs after the response (review, 19 December 2026).
    [Fact]
    public async Task An_install_whose_caller_leaves_while_the_tray_is_asked_is_answered_once_the_exchange_ends_and_the_tray_may_still_take_it()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signal = new FakeUpdateSignal { HoldFirstAsk = release.Task };
        var logs = new InstallLogs();
        await using var host = Host("windows", signal);
        UpdateReady();
        await using var factory = host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var client = factory.CreateClient();
        try
        {
            using var leaving = new CancellationTokenSource();
            var asking = client.PostAsync("/api/update/install", null, leaving.Token);
            await signal.FirstAsked.WaitAsync(Bound);
            leaving.Cancel();
            await signal.FirstCancelled.WaitAsync(Bound);
            // The tray answers after the caller has gone: no answer for 300 ms, unless the request ends first (it must not).
            await Task.WhenAny(logs.GoneLine, Task.Delay(TimeSpan.FromMilliseconds(300)));
            Assert.False(logs.GoneLine.IsCompleted);
            release.SetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(Bound));

            var line = await logs.GoneLine.WaitAsync(Bound);

            Assert.Equal(LogLevel.Information, line.Level);
            var texts = logs.Lines.Select(l => l.Text).ToList();
            var asked = texts.FindIndex(t => t.StartsWith("Install asked of the tray", StringComparison.Ordinal));
            Assert.InRange(asked, 0, texts.IndexOf(line.Text) - 1);
            Assert.DoesNotContain(logs.Lines, l => l.Text == "Install was not taken by the tray");
            Assert.DoesNotContain(logs.Lines, l => l.Level >= LogLevel.Error);
        }
        finally { release.TrySetResult(); }
    }

    // The gate is held for the whole exchange with the tray, not for the request: a second Install pressed after the first
    // caller left waits until the tray has answered the first, so the two never share the answer file and events (review,
    // 19 December 2026). The first ask is held until the second request waits its turn, or asks the tray itself.
    [Fact]
    public async Task A_caller_who_leaves_while_the_tray_is_asked_holds_the_gate_until_the_tray_answers()
    {
        var signal = new FakeUpdateSignal();
        var logs = new InstallLogs();
        await using var host = Host("windows", signal);
        UpdateReady();
        await using var factory = host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var client = factory.CreateClient();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Services.GetRequiredService<UpdateAskGate>().Waiting = () => waiting.TrySetResult();
        var giveUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.HoldFirstAsk = Task.WhenAny(signal.SecondAsk, waiting.Task, giveUp.Task);
        try
        {
            using var leaving = new CancellationTokenSource();
            var first = client.PostAsync("/api/update/install", null, leaving.Token);
            await signal.FirstAsked.WaitAsync(Bound);
            leaving.Cancel();

            var (status, body) = await InstallAsync(client).WaitAsync(Bound);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Bound));
            var line = await logs.GoneLine.WaitAsync(Bound);

            Assert.Equal(LogLevel.Information, line.Level);
            Assert.Equal(HttpStatusCode.Accepted, status);
            Assert.Equal("1.0.1", body!.Value.GetProperty("version").GetString());
            Assert.Equal(2, signal.Asks);
            Assert.Equal(1, signal.MostAtOnce);
        }
        finally { giveUp.TrySetResult(); }
    }

    // Busy checking means no (owner, 19 December 2026).
    [Fact]
    public async Task Install_while_the_tray_checks_is_refused_with_the_checking_words()
    {
        var signal = new FakeUpdateSignal { Answer = TrayAnswer.CheckingNow };
        await using var host = Host("windows", signal);
        UpdateReady();

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(UpdateInstall.CheckingCode, body!.Value.GetProperty("code").GetString());
        Assert.Equal("Dosh is checking for updates. Try again in a moment.", body.Value.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Install_by_a_member_is_forbidden_and_asks_nothing_of_the_tray()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("windows", signal);
        UpdateReady();
        _ = host.CreateClient();
        var member = await BudgetKit.AddUserAsync(host.Services, BudgetKit.Name("member"));

        var (status, _) = await InstallAsync(TestHost.As(host.CreateClient(), member));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(0, signal.Asks);
    }

    [Fact]
    public async Task Install_by_someone_not_signed_in_is_refused()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("windows", signal, testAuth: false);
        UpdateReady();

        var (status, _) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(0, signal.Asks);
    }

    [Fact]
    public async Task Install_on_a_server_is_refused_with_its_code_and_asks_nothing()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("server", signal);
        UpdateReady();

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(UpdateInstall.NotWindowsCode, body!.Value.GetProperty("code").GetString());
        Assert.Equal(UpdateInstall.NotWindowsDetail, body.Value.GetProperty("detail").GetString());
        Assert.True(body.Value.TryGetProperty("traceId", out _));
        Assert.Equal(0, signal.Asks);
    }

    [Fact]
    public async Task Install_with_no_update_ready_is_refused_with_its_code_and_asks_nothing()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("windows", signal);

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(UpdateInstall.NotReadyCode, body!.Value.GetProperty("code").GetString());
        Assert.Equal(UpdateInstall.NotReadyDetail, body.Value.GetProperty("detail").GetString());
        Assert.Equal(0, signal.Asks);
    }

    [Fact]
    public async Task Install_with_no_tray_to_ask_is_refused_with_its_code_and_asks_nothing()
    {
        var signal = new FakeUpdateSignal { Available = false };
        await using var host = Host("windows", signal);
        UpdateReady();

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(UpdateInstall.NoTrayCode, body!.Value.GetProperty("code").GetString());
        Assert.Equal(UpdateInstall.NoTrayDetail, body.Value.GetProperty("detail").GetString());
        Assert.Equal(0, signal.Asks);
    }

    // The tray refuses by not taking the request (leaving, restarting, a reset, nothing ready): 202 only once it is taken.
    [Fact]
    public async Task Install_the_tray_does_not_take_is_refused_with_its_own_code()
    {
        var signal = new FakeUpdateSignal { Answer = null };
        await using var host = Host("windows", signal);
        UpdateReady();

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(UpdateInstall.NotTakenCode, body!.Value.GetProperty("code").GetString());
        Assert.Equal(UpdateInstall.NotTakenDetail, body.Value.GetProperty("detail").GetString());
        Assert.Equal(1, signal.Asks);
    }

    // The event's name comes from the environment the tray gave the process, never from configuration (a settings file or
    // a command-line switch could otherwise point the server at another event).
    [Fact]
    public async Task An_event_name_in_configuration_is_never_read()
    {
        var host = new TestHost { Running = new FixedVersion("1.0.0") };
        host.Settings["INSTALL_KIND"] = "windows";
        host.Settings["DATA_DIR"] = _dataDir;
        host.Settings["UPDATE_INSTALL_EVENT"] = "Local\\Dosh-update-S-1-5-21-1000";
        await using var _ = host;
        UpdateReady();

        Assert.False(await CanInstallAsync(host.CreateClient()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Local\\Dosh-quit-S-1-5-21-1000")]
    [InlineData("Global\\Dosh-update-S-1-5-21-1000")]
    [InlineData("Local\\Dosh-update-accepted-S-1-5-21-1000")]
    [InlineData("Local\\Dosh-update-S-1-5-21-1000\\x")]
    [InlineData("Local\\Dosh-update-S-1-5-21-1000\n")]
    [InlineData("Local\\Dosh-update-s-1-5")]
    [InlineData("Local\\Other-update-S-1-5-21")]
    public async Task The_real_signal_takes_only_the_update_event_s_shape(string? name)
    {
        var signal = new NamedEventUpdateSignal(name, _dataDir);

        Assert.False(signal.Available);
        Assert.Null(await signal.AskAsync(CancellationToken.None));
    }

    [Fact]
    public void The_real_signal_refuses_a_name_too_long_to_be_the_trays()
    {
        Assert.True(new NamedEventUpdateSignal("Local\\Dosh-update-S-1-5-21-1000", _dataDir).Available);
        Assert.False(new NamedEventUpdateSignal("Local\\Dosh-update-S-1" + string.Concat(Enumerable.Repeat("-1000", 60)), _dataDir).Available);
    }

    [Fact]
    public void The_answered_event_is_the_update_event_s_name_with_answered_after_update()
    {
        Assert.Equal("Local\\Dosh-update-answered-S-1-5-21-1000", NamedEventUpdateSignal.AnsweredNameFor("Local\\Dosh-update-S-1-5-21-1000"));
    }

    private const string Id = "0123456789abcdef0123456789abcdef";
    private const string Req = ",\"request\":\"" + Id + "\"";

    public static TheoryData<string, string?, string?> Answers => new()
    {
        { "{\"answer\":\"taken\",\"version\":\"1.0.1\"" + Req + "}", "taken", "1.0.1" },
        { "{\"answer\":\"taken\",\"version\":\"1.0.1-test.4\"" + Req + "}", "taken", "1.0.1-test.4" },
        { "{\"answer\":\"checking\"" + Req + "}", "checking", null },
        { "{\"answer\":\"taken\",\"version\":\"1.0.1\"}", null, null },
        { "{\"answer\":\"taken\",\"version\":\"1.0.1\",\"request\":\"ffffffffffffffffffffffffffffffff\"}", null, null },
        { "{\"answer\":\"taken\"" + Req + "}", null, null },
        { "{\"answer\":\"taken\",\"version\":\"v1.0.1\"" + Req + "}", null, null },
        { "{\"answer\":\"taken\",\"version\":\"1.0.1\\ud800\"" + Req + "}", null, null },
        { "{\"answer\":\"later\"" + Req + "}", null, null },
        { "[\"taken\"]", null, null },
        { "{\"answer\":\"checking\"" + Req + new string(' ', 2048) + "}", null, null },
        { "", null, null },
    };

    // The tray's answer file (docs/SPEC.md 4.36), read as update.json is: bounded, never throwing, anything else no answer.
    [Theory]
    [MemberData(nameof(Answers))]
    public async Task The_trays_answer_file_is_read_only_in_its_two_shapes_for_this_request(string text, string? kind, string? version)
    {
        File.WriteAllText(Path.Combine(_dataDir, TrayAnswerFile.FileName), text, new UTF8Encoding(false));

        var answer = await TrayAnswerFile.ReadAsync(_dataDir, Id);

        Assert.Equal(kind, answer is null ? null : answer.Checking ? "checking" : "taken");
        Assert.Equal(version, answer?.Version);
    }
}
