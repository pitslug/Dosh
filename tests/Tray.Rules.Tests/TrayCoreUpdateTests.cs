namespace Budgeting.Tray.Rules.Tests;

/// <summary>Check for updates and the scheduled checks (docs/SPEC.md 4.35), through <see cref="TrayCore"/>.</summary>
public class TrayCoreUpdateTests
{
    [Fact]
    public void The_tray_checks_for_updates_as_it_starts()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();

        Assert.Equal(1, rig.Releases.Checks);
        // The start's own check says nothing when nothing is newer.
        Assert.Empty(rig.Desktop.Notices);
    }

    [Fact]
    public void Check_for_updates_says_up_to_date_when_nothing_is_newer()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.Equal(2, rig.Releases.Checks);
        Assert.Equal([rig.Words(TrayWords.UpToDate)], rig.Desktop.Notices);
    }

    [Fact]
    public void Check_for_updates_says_when_the_check_failed()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Releases.FailNextCheck = new HttpRequestException();

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.Equal([TrayWords.CheckFailed], rig.Desktop.Notices);
        Assert.Contains("The update check failed: HttpRequestException.", rig.Log.Lines);
    }

    [Fact]
    public void Check_for_updates_finding_a_new_update_says_only_the_ready_notice_once()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Releases.Newer = "1.0.1";

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.Equal([rig.Words(TrayWords.UpdateReady)], rig.Desktop.Notices);
    }

    [Fact]
    public void Check_for_updates_says_the_ready_words_again_for_an_update_announced_before()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        Assert.Equal([rig.Words(TrayWords.UpdateReady)], rig.Desktop.Notices);

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.Equal([rig.Words(TrayWords.UpdateReady), rig.Words(TrayWords.UpdateReady)], rig.Desktop.Notices);
    }

    [Fact]
    public void A_press_while_a_check_runs_joins_it_and_is_greyed_until_answered()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.HoldChecks = true;
        rig.BeginRunning();
        Assert.True(rig.Menu.CheckForUpdatesEnabled);

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.Equal(1, rig.Releases.Checks);
        Assert.False(rig.Menu.CheckForUpdatesEnabled);

        rig.Releases.ReleaseChecks();
        rig.Pump();

        Assert.Equal(1, rig.Releases.Checks);
        Assert.Equal([rig.Words(TrayWords.UpToDate)], rig.Desktop.Notices);
        Assert.True(rig.Menu.CheckForUpdatesEnabled);
    }

    [Fact]
    public void A_second_press_while_the_first_is_answered_is_refused()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Releases.HoldChecks = true;

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        rig.Releases.ReleaseChecks();
        rig.Pump();

        Assert.Equal([rig.Words(TrayWords.UpToDate)], rig.Desktop.Notices);
    }

    [Fact]
    public void A_check_past_its_deadline_fails_and_leaves_the_entry_usable()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Releases.HoldChecks = true;

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();
        rig.Clock.Advance(UpdateRules.CheckDeadline - TimeSpan.FromSeconds(1));
        rig.Pump();
        Assert.Empty(rig.Desktop.Notices);
        Assert.False(rig.Menu.CheckForUpdatesEnabled);

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        rig.Pump();

        Assert.Equal([TrayWords.CheckFailed], rig.Desktop.Notices);
        Assert.True(rig.Menu.CheckForUpdatesEnabled);
        Assert.Contains("The update check failed: TimeoutException.", rig.Log.Lines);
    }

    [Fact]
    public void With_update_checks_off_check_for_updates_is_hidden_and_a_press_does_nothing()
    {
        using var rig = TrayRig.Settled(checksOff: true);
        rig.BeginRunning();

        Assert.False(rig.Menu.CheckForUpdatesVisible);
        Assert.False(rig.Menu.RestartToUpdateVisible);

        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        Assert.Empty(rig.Desktop.Notices);
        Assert.Equal(0, rig.Releases.Checks);
    }

    [Fact]
    public void Housekeeping_checks_again_once_24_hours_have_passed()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Clock.Advance(TimeSpan.FromHours(23));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Equal(1, rig.Releases.Checks);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Equal(2, rig.Releases.Checks);
        // A scheduled check says nothing when nothing is newer.
        Assert.Empty(rig.Desktop.Notices);
    }

    [Fact]
    public void A_pressed_check_counts_as_the_days_check()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Clock.Advance(TimeSpan.FromHours(12));
        rig.Core.CheckForUpdatesPressed();
        rig.Pump();

        rig.Clock.Advance(TimeSpan.FromHours(13));
        rig.Core.Housekeep();
        rig.Pump();

        Assert.Equal(2, rig.Releases.Checks);
    }

    [Fact]
    public void No_daily_check_starts_while_quit_waits_for_the_server()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();
        rig.Core.Quit();
        rig.Pump();

        rig.Clock.Advance(TimeSpan.FromHours(25));
        rig.Core.Housekeep();
        rig.Pump();

        Assert.Equal(1, rig.Releases.Checks);
    }

    [Fact]
    public void Housekeeping_prunes_the_logs_once_a_day()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.Housekeep();
        Assert.Equal(0, rig.Log.Prunes);

        rig.Clock.Advance(TimeSpan.FromHours(15));
        rig.Core.Housekeep();
        rig.Core.Housekeep();
        Assert.Equal(1, rig.Log.Prunes);
    }
}
