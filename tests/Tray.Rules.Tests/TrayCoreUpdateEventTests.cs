namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// Install from the web page (docs/SPEC.md 4.35 and 4.36), simpler model (owner, 19 December 2026): the server signals the
/// update event and waits for the tray's answer (the update-answered event, <see cref="FakeDesktop.UpdateRequestsAnswered"/>,
/// with <c>update-answer.json</c> saying what). The tray takes a request only when it acts on it at once, and its answer names
/// the version it installs; while it checks it answers "checking"; otherwise it gives no answer. A request older than the
/// server's wait is ignored. Nothing is deferred. Clicking a notification is Open. Through <see cref="TrayCore"/>.
/// </summary>
public class TrayCoreUpdateEventTests
{
    private static string? AnswerFile(TrayRig rig)
    {
        var path = Path.Combine(rig.ConfigFolder, UpdateState.AnswerFileName);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    [Fact]
    public void A_request_is_taken_with_the_version_installed_and_restarts_to_update_with_no_browser()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(1, rig.Desktop.UpdateRequestsAnswered);
        Assert.Equal("{\"answer\":\"taken\",\"version\":\"1.0.1\"}", AnswerFile(rig));
        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
        Assert.Equal([UpdateRules.NoBrowserArgument], rig.Releases.ApplyArguments.Single());
        Assert.True(rig.Desktop.Closed);
        Assert.Contains("The update event was signalled.", rig.Log.Lines);
    }

    [Fact]
    public void Restart_to_update_from_the_menu_starts_the_tray_again_with_no_arguments_so_it_opens_the_browser()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        rig.Core.RestartToUpdate();
        rig.Pump();

        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
        Assert.Empty(rig.Releases.ApplyArguments.Single());
    }

    [Fact]
    public void A_request_with_no_update_ready_gets_no_answer()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(0, rig.Desktop.UpdateRequestsAnswered);
        Assert.Null(AnswerFile(rig));
        Assert.Empty(rig.Run.Stops);
        Assert.False(rig.Desktop.Closed);
    }

    // Busy checking means no (owner, 19 December 2026): the answer says so, and nothing restarts when the check ends.
    [Fact]
    public void A_request_during_a_check_is_answered_checking_and_nothing_restarts_when_the_check_ends()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.Newer = "1.0.2";
        rig.Releases.HoldChecks = true;
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        rig.Core.UpdateEventSignalled();
        rig.Pump();
        Assert.Equal(1, rig.Desktop.UpdateRequestsAnswered);
        Assert.Equal("{\"answer\":\"checking\"}", AnswerFile(rig));

        rig.Releases.ReleaseChecks();
        rig.Pump();

        Assert.Empty(rig.Run.Stops);
        Assert.Empty(rig.Releases.Applies);
        Assert.False(rig.Desktop.Closed);
    }

    [Fact]
    public void A_request_older_than_the_servers_wait_is_ignored()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        // The tray's thread was stalled: the request reaches it after the server stopped waiting and answered 409.
        rig.Core.UpdateEventSignalled();
        rig.Clock.Advance(UpdateRules.RequestFreshFor + TimeSpan.FromMilliseconds(1));
        rig.Pump();

        Assert.Equal(0, rig.Desktop.UpdateRequestsAnswered);
        Assert.Empty(rig.Run.Stops);
        Assert.Contains("The update the page asked for was ignored: it came too late.", rig.Log.Lines);
    }

    [Fact]
    public void A_request_within_the_servers_wait_is_taken()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Clock.Advance(UpdateRules.RequestFreshFor);
        rig.Pump();

        Assert.Equal(1, rig.Desktop.UpdateRequestsAnswered);
    }

    [Fact]
    public void A_request_whose_answer_cannot_be_written_gets_no_answer_and_restarts_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        // A folder by the answer's name: the write fails as a held file would.
        Directory.CreateDirectory(Path.Combine(rig.ConfigFolder, UpdateState.AnswerFileName));

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(0, rig.Desktop.UpdateRequestsAnswered);
        Assert.Empty(rig.Run.Stops);
        Assert.False(rig.Desktop.Closed);
    }

    [Fact]
    public void A_request_waits_silently_for_a_server_that_has_not_answered()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.Begin();

        rig.Core.UpdateEventSignalled();
        rig.Pump();
        Assert.Equal(1, rig.Desktop.UpdateRequestsAnswered);
        Assert.Empty(rig.Run.Stops);

        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.Equal([UpdateRules.NoBrowserArgument], rig.Releases.ApplyArguments.Single());
        Assert.Empty(rig.Desktop.Browser);
    }

    [Fact]
    public void A_request_closes_the_trays_questions()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(1, rig.Dialogs.ClosedAll);
    }

    [Fact]
    public void A_request_after_a_restart_to_update_has_begun_gets_no_answer()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Run.HoldStops = true;
        rig.Core.RestartToUpdate();
        rig.Pump();

        rig.Core.UpdateEventSignalled();
        rig.Pump();
        rig.Run.ReleaseStops();
        rig.Pump();

        Assert.Equal(0, rig.Desktop.UpdateRequestsAnswered);
        Assert.Empty(rig.Releases.ApplyArguments.Single());
    }

    [Fact]
    public void A_request_during_a_password_reset_gets_no_answer()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Dialogs.Reset = _ => new ResetRequest("sam", "a new password");
        rig.Run.HoldStops = true;
        rig.Core.ResetPressed();
        rig.Pump();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(0, rig.Desktop.UpdateRequestsAnswered);
        Assert.Contains("The update the page asked for was refused: the tray is busy.", rig.Log.Lines);
    }

    [Fact]
    public void Nothing_runs_for_a_request_once_the_tray_has_closed()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Core.Quit();
        rig.Pump();
        Assert.True(rig.Desktop.Closed);
        var posts = rig.Thread.CorePosts;

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(posts, rig.Thread.CorePosts);
        Assert.Equal(0, rig.Desktop.UpdateRequestsAnswered);
        Assert.DoesNotContain("The update event was signalled.", rig.Log.Lines);
    }

    [Fact]
    public void An_update_that_cannot_start_from_a_request_starts_the_server_again_and_says_so()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.FailApplies = new InvalidOperationException();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.False(rig.Desktop.Closed);
        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.Equal(rig.Words(TrayWords.UpdateFailed), rig.Desktop.Notices[^1]);
    }

    [Fact]
    public void A_tray_started_for_the_pages_restart_opens_no_browser_when_the_server_answers()
    {
        using var rig = TrayRig.Settled(noBrowser: true);

        rig.BeginRunning();

        Assert.Empty(rig.Desktop.Browser);
    }

    [Fact]
    public void A_tray_started_with_no_arguments_still_opens_the_browser()
    {
        using var rig = TrayRig.Settled();

        rig.BeginRunning();

        Assert.Equal([Ports.First], rig.Desktop.Browser);
    }

    [Fact]
    public void The_server_is_given_the_update_event_s_name_when_the_tray_has_one()
    {
        using var rig = TrayRig.Settled(updateEventName: "Local\\Dosh-update-S-1-5-21-1000");

        rig.Begin();

        Assert.Equal("Local\\Dosh-update-S-1-5-21-1000", rig.Run.Environment["UPDATE_INSTALL_EVENT"]);
    }

    // A click cannot say which notification was clicked (an older one, or one in the notification centre), so a click never
    // restarts: it opens the pages, where the Install box is (docs/SPEC.md 4.35).
    [Fact]
    public void Clicking_a_notification_opens_the_pages_and_never_restarts_to_update()
    {
        using var rig = TrayRig.Settled(noBrowser: true);
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        Assert.Equal(rig.Words(TrayWords.UpdateReady), rig.Desktop.Notices[^1]);

        rig.Core.NoticeClicked();
        rig.Pump();

        Assert.Equal([Ports.First], rig.Desktop.Browser);
        Assert.Empty(rig.Run.Stops);
        Assert.Empty(rig.Releases.Applies);
        Assert.False(rig.Desktop.Closed);
    }
}
