using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.About;
using Budgeting.Api.Tests.Budgets;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.About;

/// <summary>A tray to ask, as the test says: there or not, and taking the request or not. Counts the requests.</summary>
public sealed class FakeUpdateSignal : IUpdateSignal
{
    public bool Available { get; set; } = true;

    public bool Accepts { get; set; } = true;

    public int Asks { get; private set; }

    public Task<bool> AskAsync(CancellationToken cancellationToken)
    {
        Asks++;
        return Task.FromResult(Available && Accepts);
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
    public async Task Install_signals_the_tray_once_and_answers_202_with_no_body()
    {
        var signal = new FakeUpdateSignal();
        await using var host = Host("windows", signal);
        UpdateReady();

        var (status, body) = await InstallAsync(host.CreateClient());

        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Null(body);
        Assert.Equal(1, signal.Asks);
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
        var signal = new FakeUpdateSignal { Accepts = false };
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
    public void The_real_signal_takes_only_the_update_event_s_shape(string? name)
    {
        var signal = new NamedEventUpdateSignal(name);

        Assert.False(signal.Available);
        Assert.False(signal.AskAsync(CancellationToken.None).GetAwaiter().GetResult());
    }

    [Fact]
    public void The_real_signal_refuses_a_name_too_long_to_be_the_trays()
    {
        Assert.True(new NamedEventUpdateSignal("Local\\Dosh-update-S-1-5-21-1000").Available);
        Assert.False(new NamedEventUpdateSignal("Local\\Dosh-update-S-1" + string.Concat(Enumerable.Repeat("-1000", 60))).Available);
    }

    [Fact]
    public void The_accepted_event_is_the_update_event_s_name_with_accepted_after_update()
    {
        Assert.Equal("Local\\Dosh-update-accepted-S-1-5-21-1000", NamedEventUpdateSignal.AcceptedNameFor("Local\\Dosh-update-S-1-5-21-1000"));
    }
}
