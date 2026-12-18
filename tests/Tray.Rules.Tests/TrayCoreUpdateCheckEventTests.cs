namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// Check for updates from the web page (docs/SPEC.md 4.35 and 4.36, owner 19 December 2026): the server signals the update
/// check event and asks nothing more; the tray, on its own thread, runs its check (the one under way, when there is one) and
/// the check writes <c>update-check.json</c> when it ends. Through <see cref="TrayCore"/>.
/// </summary>
public class TrayCoreUpdateCheckEventTests
{
    private const string CheckEvent = "Local\\Dosh-update-check-S-1-5-21-1000";

    private static string? CheckFile(TrayRig rig)
    {
        var path = Path.Combine(rig.ConfigFolder, UpdateState.CheckFileName);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    [Fact]
    public void A_signal_runs_a_check_on_the_trays_thread_and_its_outcome_is_written()
    {
        using var rig = TrayRig.Settled(checkEventName: CheckEvent);
        rig.BeginRunning();
        File.Delete(Path.Combine(rig.ConfigFolder, UpdateState.CheckFileName));
        rig.Releases.Newer = "1.0.1";
        var posts = rig.Thread.CorePosts;

        rig.Core.UpdateCheckEventSignalled();
        Assert.Equal(1, rig.Releases.Checks);
        rig.Pump();

        Assert.True(rig.Thread.CorePosts > posts);
        Assert.Equal(2, rig.Releases.Checks);
        Assert.Contains("\"outcome\":\"found\"", CheckFile(rig));
        Assert.True(File.Exists(Path.Combine(rig.ConfigFolder, UpdateState.FileName)));
        Assert.Contains("The update check event was signalled.", rig.Log.Lines);
        Assert.Equal(rig.Words(TrayWords.UpdateReady), rig.Desktop.Notices[^1]);
    }

    [Fact]
    public void A_signal_while_a_check_runs_joins_it_and_asks_the_releases_once()
    {
        using var rig = TrayRig.Settled(checkEventName: CheckEvent);
        rig.BeginRunning();
        rig.Releases.HoldChecks = true;
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        Assert.Equal(2, rig.Releases.Checks);

        rig.Core.UpdateCheckEventSignalled();
        rig.Core.UpdateCheckEventSignalled();
        rig.Pump();
        rig.Releases.ReleaseChecks();
        rig.Pump();

        Assert.Equal(2, rig.Releases.Checks);
        Assert.Contains("\"outcome\":\"upToDate\"", CheckFile(rig));
    }

    [Fact]
    public void A_signal_while_the_tray_is_leaving_checks_nothing()
    {
        using var rig = TrayRig.Settled(checkEventName: CheckEvent);
        rig.Begin();
        // Quit while the server starts: the tray waits for it, then leaves.
        rig.Core.Quit();
        rig.Pump();
        var checks = rig.Releases.Checks;

        rig.Core.UpdateCheckEventSignalled();
        rig.Pump();

        Assert.Equal(checks, rig.Releases.Checks);
    }

    [Fact]
    public void A_signal_after_the_tray_has_closed_is_not_posted()
    {
        using var rig = TrayRig.Settled(checkEventName: CheckEvent);
        rig.BeginRunning();
        rig.Core.Quit();
        rig.Pump();
        Assert.True(rig.Desktop.Closed);
        var posts = rig.Thread.CorePosts;

        rig.Core.UpdateCheckEventSignalled();
        rig.Pump();

        Assert.Equal(posts, rig.Thread.CorePosts);
    }

    [Fact]
    public void The_server_is_given_the_check_events_name_only_when_the_tray_checks_for_updates()
    {
        using (var rig = TrayRig.Settled(checkEventName: CheckEvent))
        {
            rig.Begin();
            Assert.Equal(CheckEvent, rig.Run.Environment["UPDATE_CHECK_EVENT"]);
        }

        using (var off = TrayRig.Settled(checksOff: true, checkEventName: CheckEvent))
        {
            off.Begin();
            Assert.False(off.Run.Environment.ContainsKey("UPDATE_CHECK_EVENT"));
        }
    }

    // Review, 19 December 2026: a press after the daily check has begun downloading still sees a record it can wait on.
    [Fact]
    public void A_signal_while_the_daily_check_downloads_says_downloading_again_with_a_fresh_moment()
    {
        using var rig = TrayRig.Settled(checkEventName: CheckEvent);
        rig.Releases.Newer = "1.0.1";
        rig.Releases.HoldDownloads = true;
        rig.BeginRunning();
        Assert.Contains("\"outcome\":\"downloading\"", CheckFile(rig));

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        rig.Core.UpdateCheckEventSignalled();
        rig.Pump();

        using var doc = System.Text.Json.JsonDocument.Parse(CheckFile(rig)!);
        Assert.Equal(rig.Clock.GetUtcNow(), doc.RootElement.GetProperty("at").GetDateTimeOffset());
        Assert.Equal("downloading", doc.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(1, rig.Releases.Checks);
    }
}
