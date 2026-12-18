using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.About;
using Budgeting.Api.Tests.Budgets;
using Microsoft.Extensions.DependencyInjection;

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
    /// When set, each ask is held until another ask arrives or the test's own bound passes, so two requests that are not
    /// serialised are seen asking at once.
    /// </summary>
    public bool HoldForASecondAsk { get; set; }

    private int asks;
    private int atOnce;
    private readonly object sync = new();
    private readonly TaskCompletionSource secondAsk = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<TrayAnswer?> AskAsync(CancellationToken cancellationToken)
    {
        var asked = Interlocked.Increment(ref asks);
        var now = Interlocked.Increment(ref atOnce);
        lock (sync) MostAtOnce = Math.Max(MostAtOnce, now);
        if (asked >= 2) secondAsk.TrySetResult();
        // The test's own bound: long enough for a second request to arrive, if nothing holds it back.
        if (HoldForASecondAsk && asked == 1) await Task.WhenAny(secondAsk.Task, Task.Delay(TimeSpan.FromSeconds(1)));
        Interlocked.Decrement(ref atOnce);
        return Available ? Answer : null;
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

    // One ask at a time: two Installs pressed together never ask the tray at once (third review, 19 December 2026).
    [Fact]
    public async Task Two_installs_at_once_ask_the_tray_one_after_the_other()
    {
        var signal = new FakeUpdateSignal { HoldForASecondAsk = true };
        await using var host = Host("windows", signal);
        UpdateReady();
        var client = host.CreateClient();

        var results = await Task.WhenAll(InstallAsync(client), InstallAsync(client));

        Assert.All(results, r => Assert.Equal(HttpStatusCode.Accepted, r.Status));
        Assert.Equal(2, signal.Asks);
        Assert.Equal(1, signal.MostAtOnce);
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
