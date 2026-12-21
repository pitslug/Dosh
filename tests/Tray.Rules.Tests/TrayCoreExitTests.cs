namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// The server exiting on its own, Quit, the uninstall's quit event, Windows ending the session and Restart to update
/// (docs/SPEC.md 4.34 "Starting and stopping", 4.35), through <see cref="TrayCore"/>.
/// </summary>
public class TrayCoreExitTests
{
    [Fact]
    public void A_server_exiting_on_its_own_is_started_again_three_times_in_five_minutes_with_a_notice_then_stays_stopped()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        for (var i = 1; i <= 3; i++)
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(30));
            rig.Run.ExitOnItsOwn(1);
            rig.Pump();
            Assert.Equal(i + 1, rig.Server.Runs.Count);
            Assert.Equal(ServerState.Starting, rig.Core.State);
            Assert.True(rig.Server.Runs[i - 1].Disposed);
            rig.Run.Answer();
            rig.Pump();
        }
        Assert.Equal(Enumerable.Repeat(rig.Words(TrayWords.RestartedNotice), 3), rig.Desktop.Notices);

        rig.Run.ExitOnItsOwn(1);
        rig.Pump();

        Assert.Equal(4, rig.Server.Runs.Count);
        Assert.Equal(ServerState.Stopped, rig.Core.State);
        Assert.Equal(rig.Words(TrayWords.Stopped), rig.Desktop.Notices[^1]);
        Assert.Equal(TrayLook.Stopped, rig.Desktop.Look);
        Assert.True(rig.Menu.StartAgainVisible);

        rig.Core.StartAgain();
        rig.Pump();
        Assert.Equal(5, rig.Server.Runs.Count);
        Assert.Equal(ServerState.Starting, rig.Core.State);
    }

    [Fact]
    public void Restarts_are_allowed_again_once_the_first_is_five_minutes_old()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        for (var i = 0; i < 3; i++)
        {
            rig.Run.ExitOnItsOwn(1);
            rig.Pump();
            rig.Run.Answer();
            rig.Pump();
        }
        rig.Clock.Advance(RestartLimiter.Window);

        rig.Run.ExitOnItsOwn(1);
        rig.Pump();

        Assert.Equal(5, rig.Server.Runs.Count);
        Assert.Equal(ServerState.Starting, rig.Core.State);
    }

    [Fact]
    public void A_server_that_exits_before_it_first_answers_stays_stopped_with_start_again_and_is_not_started_again()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();

        // It may have found its database held by another server, or its port taken: starting it again would end the same way.
        rig.Run.ExitOnItsOwn(3);
        rig.Pump();

        Assert.Single(rig.Server.Runs);
        Assert.Equal(ServerState.Stopped, rig.Core.State);
        Assert.Equal(TrayLook.Stopped, rig.Desktop.Look);
        Assert.Equal([rig.Words(TrayWords.Stopped)], rig.Desktop.Notices);
        Assert.True(rig.Menu.StartAgainVisible);
        Assert.True(rig.Run.Disposed);

        rig.Core.StartAgain();
        rig.Pump();
        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.Equal(ServerState.Starting, rig.Core.State);
    }

    [Fact]
    public void A_restarted_server_that_exits_before_it_answers_stays_stopped_too()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Run.ExitOnItsOwn(1);
        rig.Pump();
        Assert.Equal(2, rig.Server.Runs.Count);

        rig.Run.ExitOnItsOwn(1);
        rig.Pump();

        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.Equal(ServerState.Stopped, rig.Core.State);
        Assert.Equal(rig.Words(TrayWords.Stopped), rig.Desktop.Notices[^1]);
    }

    [Fact]
    public void A_server_that_exits_while_upgrading_stays_stopped()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();
        rig.Run.Slow();
        rig.Pump();

        rig.Run.ExitOnItsOwn(1);
        rig.Pump();

        Assert.Single(rig.Server.Runs);
        Assert.Equal(ServerState.Stopped, rig.Core.State);
    }

    [Fact]
    public void Start_again_does_nothing_unless_the_server_is_stopped()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.StartAgain();
        rig.Pump();

        Assert.Single(rig.Server.Runs);
        Assert.False(rig.Menu.StartAgainVisible);
    }

    [Fact]
    public void Quit_stops_the_server_within_its_wait_and_closes_the_tray()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.Quit();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.True(rig.Desktop.Closed);
        Assert.Equal(1, rig.Dialogs.ClosedAll);
        Assert.Empty(rig.Releases.Applies);
    }

    [Fact]
    public void Quit_during_a_migration_says_so_waits_for_the_answer_then_stops_the_server()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();
        rig.Run.Slow();

        rig.Core.Quit();
        rig.Pump();

        Assert.Equal([rig.Words(TrayWords.UpgradingQuit)], rig.Desktop.Notices);
        Assert.Empty(rig.Run.Stops);
        Assert.False(rig.Desktop.Closed);

        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.True(rig.Desktop.Closed);
        // The pages are not opened for a server that is only answering to be stopped.
        Assert.Empty(rig.Desktop.Browser);
    }

    [Fact]
    public void Quit_while_the_server_starts_and_then_ends_unanswered_still_closes_the_tray()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();
        rig.Core.Quit();
        rig.Pump();

        rig.Run.ExitOnItsOwn(1);
        rig.Pump();

        Assert.True(rig.Desktop.Closed);
        Assert.Single(rig.Server.Runs);
    }

    [Fact]
    public void Quit_with_an_update_ready_applies_it_once_the_server_has_stopped()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Run.HoldStops = true;

        rig.Core.Quit();
        rig.Pump();
        Assert.Empty(rig.Releases.Applies);

        rig.Run.ReleaseStops();
        rig.Pump();

        Assert.Equal([("1.0.1", false)], rig.Releases.Applies);
        Assert.True(rig.Desktop.Closed);
    }

    [Fact]
    public void A_second_quit_while_the_first_stops_the_server_changes_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Run.HoldStops = true;
        rig.Core.Quit();
        rig.Pump();

        rig.Core.Quit();
        rig.Pump();
        rig.Run.ReleaseStops();
        rig.Pump();

        Assert.Single(rig.Run.Stops);
        Assert.True(rig.Desktop.Closed);
    }

    [Fact]
    public void The_quit_event_quits_but_never_applies_a_ready_update()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        Assert.True(rig.Updates.IsReady);

        rig.Core.QuitEventSignalled();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.True(rig.Desktop.Closed);
        Assert.Empty(rig.Releases.Applies);
        Assert.Contains("The quit event was signalled.", rig.Log.Lines);
    }

    [Fact]
    public void Windows_ending_the_session_stops_even_a_starting_server_on_the_trays_thread_and_applies_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.Begin();
        Assert.True(rig.Updates.IsReady);

        rig.Core.SessionEnded();

        Assert.Equal([ServerStops.SessionEndWait], rig.Run.StopsOnTheThread);
        Assert.Empty(rig.Run.Stops);
        Assert.True(rig.Desktop.Closed);
        rig.Pump();
        Assert.Empty(rig.Releases.Applies);
    }

    // A fake run reports no exit once a stop was asked, so "after the tray closed" is tested with events that can still
    // arrive then: the quit event (its log line) and a held check's answer.
    [Fact]
    public void Nothing_posted_before_the_tray_closed_runs_after_it()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        // Queued behind Quit's own post, so it reaches the thread only once the tray has closed.
        rig.Core.Quit();
        rig.Core.QuitEventSignalled();
        rig.Pump();

        Assert.True(rig.Desktop.Closed);
        Assert.DoesNotContain("The quit event was signalled.", rig.Log.Lines);
    }

    [Fact]
    public void Nothing_is_posted_or_shown_once_the_tray_has_closed()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Releases.HoldChecks = true;
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        rig.Core.Quit();
        rig.Pump();
        Assert.True(rig.Desktop.Closed);
        var notices = rig.Desktop.Notices.Count;
        var draws = rig.Desktop.Draws;
        var posts = rig.Thread.CorePosts;

        rig.Core.QuitEventSignalled();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.ReleaseChecks();
        rig.Pump();

        Assert.DoesNotContain("The quit event was signalled.", rig.Log.Lines);
        Assert.DoesNotContain("An update is ready.", rig.Log.Lines);
        Assert.Equal(notices, rig.Desktop.Notices.Count);
        Assert.Equal(draws, rig.Desktop.Draws);
        // Nothing is even posted: the shell's thread may be gone.
        Assert.Equal(posts, rig.Thread.CorePosts);
        Assert.Single(rig.Server.Runs);
    }

    [Fact]
    public void Restart_to_update_is_shown_only_while_an_update_is_ready()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        Assert.False(rig.Menu.RestartToUpdateVisible);

        rig.Releases.Newer = "1.0.1";
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.True(rig.Menu.RestartToUpdateVisible);
        Assert.True(rig.Menu.RestartToUpdateEnabled);
        Assert.Equal([rig.Words(TrayWords.UpdateReady)], rig.Desktop.Notices);
    }

    [Fact]
    public void Restart_to_update_is_greyed_and_refused_while_a_check_runs_and_applies_with_a_restart_after()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.HoldChecks = true;

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        Assert.True(rig.Menu.RestartToUpdateVisible);
        Assert.False(rig.Menu.RestartToUpdateEnabled);

        rig.Core.RestartToUpdate();
        rig.Pump();
        Assert.Empty(rig.Run.Stops);

        rig.Releases.ReleaseChecks();
        rig.Pump();
        Assert.True(rig.Menu.RestartToUpdateEnabled);

        rig.Core.RestartToUpdate();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
        Assert.True(rig.Desktop.Closed);
    }

    [Fact]
    public void Restart_to_update_waits_silently_for_a_server_that_has_not_answered()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.Begin();
        var notices = rig.Desktop.Notices.Count;

        rig.Core.RestartToUpdate();
        rig.Pump();
        Assert.Empty(rig.Run.Stops);
        Assert.Equal(notices, rig.Desktop.Notices.Count);

        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
        Assert.True(rig.Desktop.Closed);
        Assert.Empty(rig.Desktop.Browser);
    }

    [Fact]
    public void Restart_to_update_that_cannot_start_the_update_starts_the_server_again_and_says_so()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.FailApplies = new InvalidOperationException();

        rig.Core.RestartToUpdate();
        rig.Pump();

        Assert.False(rig.Desktop.Closed);
        Assert.Equal(rig.Words(TrayWords.UpdateFailed), rig.Desktop.Notices[^1]);
        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.True(rig.Server.Runs[0].Disposed);
        Assert.Equal(ServerState.Starting, rig.Core.State);
        Assert.Contains("The update could not be applied: InvalidOperationException.", rig.Log.Lines);

        // The update stays ready, and the tray takes presses again.
        rig.Run.Answer();
        rig.Pump();
        Assert.True(rig.Menu.RestartToUpdateVisible);
        rig.Core.Quit();
        rig.Pump();
        Assert.Equal([("1.0.1", true), ("1.0.1", false)], rig.Releases.Applies);
    }

    [Fact]
    public void A_quit_while_restart_to_update_stops_the_server_quits_without_applying_when_the_update_cannot_start()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.FailApplies = new InvalidOperationException();
        rig.Run.HoldStops = true;

        rig.Core.RestartToUpdate();
        rig.Pump();
        rig.Core.Quit();
        rig.Pump();
        rig.Run.ReleaseStops();
        rig.Pump();

        Assert.True(rig.Desktop.Closed);
        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
        Assert.Single(rig.Server.Runs);
    }

    [Fact]
    public void Quit_while_the_server_is_only_starting_says_it_is_starting_and_waits_for_the_answer()
    {
        // Owner, 18 December 2026: "upgrading" only once 30 seconds have passed without an answer.
        using var rig = TrayRig.Settled();
        rig.Begin();
        Assert.Equal(ServerState.Starting, rig.Core.State);

        rig.Core.Quit();
        rig.Pump();

        Assert.Equal([rig.Words(TrayWords.StartingQuit)], rig.Desktop.Notices);
        Assert.Empty(rig.Run.Stops);
        Assert.False(rig.Desktop.Closed);
    }
}
