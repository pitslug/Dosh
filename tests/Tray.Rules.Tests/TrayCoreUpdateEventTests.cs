namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// Install from the web page (docs/SPEC.md 4.35 and 4.36): the server signals the update event, which the tray answers as
/// Restart to update with every one of its rules, except that the tray that starts again opens no browser tab (the page
/// reloads itself). Clicking the Update ready notice is Restart to update too, and that one opens the browser as the menu's
/// does. Through <see cref="TrayCore"/>.
/// </summary>
public class TrayCoreUpdateEventTests
{
    [Fact]
    public void The_update_event_restarts_to_update_and_the_tray_that_starts_again_opens_no_browser()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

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
    public void The_update_event_with_no_update_ready_does_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Empty(rig.Run.Stops);
        Assert.Empty(rig.Releases.Applies);
        Assert.False(rig.Desktop.Closed);
    }

    [Fact]
    public void The_update_event_is_refused_while_a_check_runs()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.HoldChecks = true;
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Empty(rig.Run.Stops);
        Assert.Empty(rig.Releases.Applies);
        Assert.False(rig.Desktop.Closed);
    }

    [Fact]
    public void The_update_event_waits_silently_for_a_server_that_has_not_answered()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.Begin();

        rig.Core.UpdateEventSignalled();
        rig.Pump();
        Assert.Empty(rig.Run.Stops);
        Assert.Empty(rig.Desktop.Notices.Where(n => n != rig.Words(TrayWords.UpdateReady)));

        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], rig.Run.Stops);
        Assert.Equal([UpdateRules.NoBrowserArgument], rig.Releases.ApplyArguments.Single());
        Assert.Empty(rig.Desktop.Browser);
    }

    [Fact]
    public void The_update_event_closes_the_trays_questions()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();

        rig.Core.UpdateEventSignalled();
        rig.Pump();

        Assert.Equal(1, rig.Dialogs.ClosedAll);
    }

    [Fact]
    public void An_update_event_after_a_restart_to_update_has_begun_changes_nothing()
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

        Assert.Empty(rig.Releases.ApplyArguments.Single());
    }

    [Fact]
    public void Nothing_runs_for_an_update_event_once_the_tray_has_closed()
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
        Assert.DoesNotContain("The update event was signalled.", rig.Log.Lines);
    }

    [Fact]
    public void An_update_that_cannot_start_from_the_event_starts_the_server_again_and_says_so()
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

    [Fact]
    public void Clicking_the_update_ready_notice_restarts_to_update_and_opens_the_browser()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        Assert.Equal(rig.Words(TrayWords.UpdateReady), rig.Desktop.Notices[^1]);

        rig.Core.NoticeClicked();
        rig.Pump();

        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
        Assert.Empty(rig.Releases.ApplyArguments.Single());
    }

    [Fact]
    public void Clicking_the_ready_words_check_for_updates_says_again_restarts_to_update_too()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        rig.Core.NoticeClicked();
        rig.Pump();

        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
    }

    [Fact]
    public void Clicking_any_other_notice_does_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        Assert.Equal(rig.Words(TrayWords.UpToDate), rig.Desktop.Notices[^1]);

        rig.Core.NoticeClicked();
        rig.Pump();

        Assert.Empty(rig.Run.Stops);
        Assert.False(rig.Desktop.Closed);
    }

    [Fact]
    public void Clicking_the_update_ready_notice_after_a_later_notice_replaced_it_does_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Releases.FailNextCheck = new HttpRequestException();
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        Assert.Equal(TrayWords.CheckFailed, rig.Desktop.Notices[^1]);

        rig.Core.NoticeClicked();
        rig.Pump();

        Assert.Empty(rig.Releases.Applies);
    }
}
