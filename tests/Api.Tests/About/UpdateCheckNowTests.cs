using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.About;
using Budgeting.Api.Tests.Budgets;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.About;

/// <summary>A tray to ask for a check, as the test says: there or not, and whether the signal reaches it. Counts the signals.</summary>
public sealed class FakeCheckSignal : IUpdateCheckSignal
{
    public bool Available { get; set; } = true;

    public bool Reaches { get; set; } = true;

    public int Signals => signals;

    private int signals;

    public bool Signal()
    {
        Interlocked.Increment(ref signals);
        return Available && Reaches;
    }
}

/// <summary>A clock a test sets by hand.</summary>
public sealed class SettableClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// Check for updates from the web page (docs/SPEC.md 4.36, owner 19 December 2026): the version read's <c>canCheck</c> and
/// <c>lastCheck</c>, and <c>POST /api/update/check</c>, which answers 202 with <c>{ since }</c> once it has asked for a check
/// (the release check on a server, the tray on Windows), at most once a minute. Only an administrator may. Each host runs as
/// <c>1.0.0</c>. All values are invented.
/// </summary>
public sealed class UpdateCheckNowTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "update-check-now-" + Guid.NewGuid().ToString("N"));

    public UpdateCheckNowTests() => Directory.CreateDirectory(_dataDir);

    public void Dispose()
    {
        try { Directory.Delete(_dataDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private TestHost Host(string kind, FakeCheckSignal? signal = null, string check = "on")
    {
        var host = new TestHost { Running = new FixedVersion("1.0.0"), CheckSignal = signal ?? new FakeCheckSignal() };
        host.Settings["INSTALL_KIND"] = kind;
        host.Settings["UPDATE_CHECK"] = check;
        host.Settings["UPDATE_REPOSITORY"] = "example/app";
        host.Settings["DATA_DIR"] = _dataDir;
        return host;
    }

    /// <summary>The moment the file reads are judged at: after every moment the tests write.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

    private void WriteCheckFile(string text) =>
        File.WriteAllText(Path.Combine(_dataDir, "update-check.json"), text, new UTF8Encoding(false));

    private static async Task<JsonElement> ReadAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static async Task<(HttpStatusCode Status, JsonElement? Body)> PressAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/update/check", null);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? null : JsonDocument.Parse(text).RootElement);
    }

    private static DateTimeOffset Since(JsonElement? body) => body!.Value.GetProperty("since").GetDateTimeOffset();

    private static void AssertRefused((HttpStatusCode Status, JsonElement? Body) answer, string code, string detail)
    {
        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Equal(code, answer.Body!.Value.GetProperty("code").GetString());
        Assert.Equal(detail, answer.Body!.Value.GetProperty("detail").GetString());
    }

    // ---- Who may ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task On_a_server_with_the_check_on_an_administrator_may_check_and_a_member_may_not()
    {
        await using var host = Host("server");
        var admin = host.CreateClient();
        var member = await BudgetKit.AddUserAsync(host.Services, BudgetKit.Name("member"));
        var asMember = TestHost.As(host.CreateClient(), member);

        Assert.True((await ReadAsync(admin)).GetProperty("canCheck").GetBoolean());
        Assert.False((await ReadAsync(asMember)).GetProperty("canCheck").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await PressAsync(asMember)).Status);
    }

    [Fact]
    public async Task On_a_server_with_the_check_off_nobody_may_check_and_a_press_is_refused_in_words()
    {
        await using var host = Host("server", check: "off");
        var admin = host.CreateClient();

        Assert.False((await ReadAsync(admin)).GetProperty("canCheck").GetBoolean());
        AssertRefused(await PressAsync(admin), UpdateCheckNow.OffCode, "Dosh is set not to check for updates.");
    }

    [Fact]
    public async Task On_windows_with_no_tray_to_signal_nobody_may_check_and_a_press_is_refused_in_words()
    {
        var signal = new FakeCheckSignal { Available = false };
        await using var host = Host("windows", signal);
        var admin = host.CreateClient();

        Assert.False((await ReadAsync(admin)).GetProperty("canCheck").GetBoolean());
        AssertRefused(await PressAsync(admin), UpdateCheckNow.OffCode, "Dosh is set not to check for updates.");
        Assert.Equal(0, signal.Signals);
    }

    // ---- A server ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task On_a_server_a_press_answers_202_with_since_the_servers_moment_and_asks_the_check_to_run()
    {
        await using var host = Host("server");
        var admin = host.CreateClient();
        var state = host.Services.GetRequiredService<UpdateCheckState>();
        var before = DateTimeOffset.UtcNow;

        var answer = await PressAsync(admin);

        Assert.Equal(HttpStatusCode.Accepted, answer.Status);
        Assert.Equal(new[] { "since" }, answer.Body!.Value.EnumerateObject().Select(p => p.Name).ToArray());
        var since = Since(answer.Body);
        Assert.Equal(TimeSpan.Zero, since.Offset);
        Assert.Equal(0, since.Ticks % TimeSpan.TicksPerMillisecond);
        Assert.InRange(since, UpdateCheckState.Moment(before), DateTimeOffset.UtcNow);
        Assert.True(state.AskPending);
        Assert.True(state.Asked.IsCompleted);
    }

    [Fact]
    public async Task On_a_server_a_second_press_within_a_minute_answers_the_same_since_and_asks_nothing_more()
    {
        await using var host = Host("server");
        var admin = host.CreateClient();
        var state = host.Services.GetRequiredService<UpdateCheckState>();

        var first = Since((await PressAsync(admin)).Body);
        // The release check takes the ask (the test host runs none).
        Assert.True(state.Starting());
        var second = await PressAsync(admin);

        Assert.Equal(HttpStatusCode.Accepted, second.Status);
        Assert.Equal(first, Since(second.Body));
        Assert.False(state.AskPending);
        Assert.False(state.Asked.IsCompleted);
    }

    [Fact]
    public async Task On_a_server_the_last_check_is_read_by_an_administrator_as_up_to_date_found_or_failed()
    {
        await using var host = Host("server");
        var admin = host.CreateClient();
        var member = TestHost.As(host.CreateClient(), await BudgetKit.AddUserAsync(host.Services, BudgetKit.Name("member")));
        var state = host.Services.GetRequiredService<UpdateCheckState>();
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(admin)).GetProperty("lastCheck").ValueKind);

        state.Ended(succeeded: true);
        var upToDate = (await ReadAsync(admin)).GetProperty("lastCheck");
        Assert.Equal(new[] { "at", "outcome" }, upToDate.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(state.Last!.Value.At, upToDate.GetProperty("at").GetDateTimeOffset());
        Assert.Equal("upToDate", upToDate.GetProperty("outcome").GetString());

        host.Services.GetRequiredService<LatestRelease>().Set("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1");
        Assert.Equal("found", (await ReadAsync(admin)).GetProperty("lastCheck").GetProperty("outcome").GetString());

        state.Ended(succeeded: false);
        Assert.Equal("failed", (await ReadAsync(admin)).GetProperty("lastCheck").GetProperty("outcome").GetString());

        Assert.Equal(JsonValueKind.Null, (await ReadAsync(member)).GetProperty("lastCheck").ValueKind);
    }

    // ---- Windows -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task On_windows_a_press_signals_the_tray_once_a_minute_and_answers_202_with_since()
    {
        var signal = new FakeCheckSignal();
        await using var host = Host("windows", signal);
        var admin = host.CreateClient();

        Assert.True((await ReadAsync(admin)).GetProperty("canCheck").GetBoolean());
        var first = await PressAsync(admin);
        var second = await PressAsync(admin);

        Assert.Equal(HttpStatusCode.Accepted, first.Status);
        Assert.Equal(Since(first.Body), Since(second.Body));
        Assert.Equal(1, signal.Signals);
    }

    [Fact]
    public async Task On_windows_a_signal_that_does_not_reach_the_tray_is_refused_and_the_next_press_signals_again()
    {
        var signal = new FakeCheckSignal { Reaches = false };
        await using var host = Host("windows", signal);
        var admin = host.CreateClient();

        AssertRefused(await PressAsync(admin), UpdateCheckNow.NotStartedCode, "Could not check for updates. Try again later.");
        signal.Reaches = true;
        Assert.Equal(HttpStatusCode.Accepted, (await PressAsync(admin)).Status);
        Assert.Equal(2, signal.Signals);
    }

    [Fact]
    public async Task On_windows_the_last_check_is_what_the_tray_wrote_to_update_check_json()
    {
        await using var host = Host("windows");
        var admin = host.CreateClient();
        var member = TestHost.As(host.CreateClient(), await BudgetKit.AddUserAsync(host.Services, BudgetKit.Name("member")));
        WriteCheckFile("{\"at\":\"2026-12-01T01:02:03.4567891+00:00\",\"outcome\":\"found\"}");

        var last = (await ReadAsync(admin)).GetProperty("lastCheck");

        // Read to the millisecond, as since is.
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 2, 3, 456, TimeSpan.Zero), last.GetProperty("at").GetDateTimeOffset());
        Assert.Equal("found", last.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(member)).GetProperty("lastCheck").ValueKind);
    }

    public static TheoryData<string> UnreadableCheckFiles => new()
    {
        "",
        "not json",
        "[]",
        "{\"outcome\":\"found\"}",
        "{\"at\":\"2026-12-01T01:02:03+00:00\"}",
        "{\"at\":\"2026-12-01T01:02:03+00:00\",\"outcome\":\"newer\"}",
        "{\"at\":\"yesterday\",\"outcome\":\"found\"}",
        "{\"at\":20261219,\"outcome\":\"found\"}",
        "{\"at\":\"2026-12-01T01:02:03+00:00\",\"outcome\":\"found\\uD800\"}",
        "{\"at\":\"2026-12-01T01:02:03+00:00\",\"outcome\":\"found\",\"pad\":\"" + new string('x', 1024) + "\"}",
    };

    [Theory]
    [MemberData(nameof(UnreadableCheckFiles))]
    public void An_update_check_json_of_any_other_shape_reads_as_no_check_and_never_throws(string text)
    {
        WriteCheckFile(text);

        Assert.Null(UpdateCheckFile.Read(_dataDir, Now));
    }

    // Review, 19 December 2026: the tray's two records during a download.
    [Theory]
    [InlineData("downloading")]
    [InlineData("downloadFailed")]
    public void An_update_check_json_saying_the_download_reads(string word)
    {
        WriteCheckFile("{\"at\":\"2026-12-01T01:02:03+00:00\",\"outcome\":\"" + word + "\"}");

        Assert.Equal(new LastCheckView(new DateTimeOffset(2026, 12, 1, 1, 2, 3, TimeSpan.Zero), word), UpdateCheckFile.Read(_dataDir, Now));
    }

    // Review, 19 December 2026 (advisory 3): a moment later than now was written before the clock went back; it is no check
    // that serves a press now.
    [Fact]
    public void An_update_check_json_ended_later_than_now_reads_as_no_check()
    {
        WriteCheckFile("{\"at\":\"2026-12-19T00:00:00.001+00:00\",\"outcome\":\"upToDate\"}");

        Assert.Null(UpdateCheckFile.Read(_dataDir, Now));
        Assert.NotNull(UpdateCheckFile.Read(_dataDir, Now.AddMilliseconds(1)));
    }

    [Fact]
    public void No_update_check_json_reads_as_no_check()
    {
        Assert.Null(UpdateCheckFile.Read(_dataDir, Now));
        Assert.Null(UpdateCheckFile.Read(Path.Combine(_dataDir, "missing"), Now));
    }

    [Fact]
    public void An_update_check_json_with_a_byte_order_mark_reads()
    {
        File.WriteAllText(Path.Combine(_dataDir, "update-check.json"), "{\"at\":\"2026-12-01T01:02:03+00:00\",\"outcome\":\"upToDate\"}", new UTF8Encoding(true));

        Assert.Equal(new LastCheckView(new DateTimeOffset(2026, 12, 1, 1, 2, 3, TimeSpan.Zero), "upToDate"), UpdateCheckFile.Read(_dataDir, Now));
    }

    [Theory]
    [InlineData("Local\\Dosh-update-check-S-1-5-21-1000", true)]
    [InlineData("Local\\Dosh-update-S-1-5-21-1000", false)]
    [InlineData("Local\\Dosh-update-check-", false)]
    [InlineData("Local\\Dosh-update-check-S-1-5-x", false)]
    [InlineData("Global\\Dosh-update-check-S-1-5-21-1000", false)]
    [InlineData("Local\\Dosh-update-check-S-1-5-21-1000\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_name_of_the_trays_shape_is_a_tray_to_signal(string? name, bool available)
    {
        Assert.Equal(available, new NamedEventCheckSignal(name).Available);
        Assert.False(new NamedEventCheckSignal("Local\\Dosh-update-check-S-1" + string.Concat(Enumerable.Repeat("-1", 100))).Available);
    }

    // ---- The once-a-minute rule, on a clock the test moves -----------------------------------------------------------

    [Fact]
    public void A_check_asked_within_a_minute_of_the_last_one_starting_answers_its_since_and_starts_nothing()
    {
        var clock = new SettableClock(new DateTimeOffset(2026, 12, 19, 1, 0, 0, 123, TimeSpan.Zero).AddTicks(4567));
        var state = new UpdateCheckState(clock);

        var first = state.Ask();
        clock.Now += (UpdateCheckState.MinimumGap - TimeSpan.FromMilliseconds(1));
        var second = state.Ask();
        clock.Now += (TimeSpan.FromMilliseconds(1));
        var third = state.Ask();

        Assert.Equal((new DateTimeOffset(2026, 12, 19, 1, 0, 0, 123, TimeSpan.Zero), true), first);
        Assert.Equal((first.Since, false), second);
        Assert.True(third.Started);
        Assert.Equal(first.Since + UpdateCheckState.MinimumGap, third.Since);
    }

    [Fact]
    public void A_check_withdrawn_lets_the_next_ask_start_at_once()
    {
        var clock = new SettableClock(new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var state = new UpdateCheckState(clock);

        var first = state.Ask();
        state.Withdraw(first.Since);

        Assert.True(state.Ask().Started);
    }

    // Review, 19 December 2026 (advisory 3): the moments the server gives only go forward, so a check that ends after the
    // clock was set back still ends after the press it serves, and a later press is after every earlier check.
    [Fact]
    public void A_check_ending_after_the_clock_was_set_back_still_ends_after_its_press()
    {
        var clock = new SettableClock(new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var state = new UpdateCheckState(clock);
        var (since, _) = state.Ask();
        Assert.True(state.Starting());

        clock.Now -= TimeSpan.FromMinutes(10);
        state.Ended(succeeded: true);

        Assert.True(state.Last!.Value.At > since);
    }

    [Fact]
    public void A_press_after_the_clock_was_set_back_is_after_every_earlier_check()
    {
        var clock = new SettableClock(new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var state = new UpdateCheckState(clock);
        state.Ask();
        state.Starting();
        state.Ended(succeeded: true);

        clock.Now -= TimeSpan.FromMinutes(10);
        var (since, started) = state.Ask();

        Assert.True(started);
        Assert.True(since > state.Last!.Value.At);
    }

    // Second review, 19 December 2026: on Windows the tray writes the end with the wall clock, so since is the wall clock's
    // too; only the server, which writes both, keeps them going forward.
    [Fact]
    public void On_windows_since_is_the_wall_clocks_moment_even_after_the_clock_was_set_back()
    {
        var start = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero);
        var clock = new SettableClock(start);
        var state = new UpdateCheckState(clock);
        state.Ask(endedHere: false);

        clock.Now -= TimeSpan.FromMinutes(10);
        var (since, started) = state.Ask(endedHere: false);

        Assert.True(started);
        Assert.Equal(start - TimeSpan.FromMinutes(10), since);
    }

    [Fact]
    public void A_timer_check_due_within_a_minute_of_a_press_check_is_left_out()
    {
        var clock = new SettableClock(new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var state = new UpdateCheckState(clock);
        state.Ask();
        Assert.True(state.Starting());
        state.Ended(succeeded: true);

        clock.Now += UpdateCheckState.MinimumGap - TimeSpan.FromMilliseconds(1);
        Assert.False(state.Starting());
        clock.Now += TimeSpan.FromMilliseconds(1);
        Assert.True(state.Starting());
    }

    [Fact]
    public void A_clock_set_back_never_holds_a_check_off()
    {
        var clock = new SettableClock(new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var state = new UpdateCheckState(clock);
        state.Ask();

        clock.Now -= TimeSpan.FromMinutes(10);

        Assert.True(state.Ask().Started);
    }
}
