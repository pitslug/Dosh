namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// The menu stays live under a modal dialog, and its greyed state is only as fresh as the last refresh, so every handler
/// checks again (AGENTS.md, Tray), through <see cref="TrayCore"/>.
/// </summary>
public class TrayCoreBusyTests
{
    /// <summary>A tray whose server could not start: Start again, Check for updates, Reset and Backup folder all may act.</summary>
    private static TrayRig Stopped()
    {
        var rig = TrayRig.Settled();
        rig.Server.FailNextStart = TrayRig.CannotStart();
        rig.Begin();
        Assert.Equal(ServerState.Stopped, rig.Core.State);
        return rig;
    }

    private static void PressEverything(TrayRig rig)
    {
        // Start again last: the start it makes would refuse the others on its own.
        rig.Core.CheckForUpdatesPressed();
        rig.Core.ResetPressed();
        rig.Core.BackupFolderPressed();
        rig.Core.StartAgain();
        rig.Pump();
    }

    [Fact]
    public void Every_menu_action_while_a_question_of_the_trays_own_is_open_is_greyed_and_refused()
    {
        using var rig = Stopped();
        var checks = rig.Releases.Checks;
        MenuState? underTheDialog = null;
        rig.Dialogs.Folder = _ =>
        {
            underTheDialog = rig.Menu;
            PressEverything(rig);
            return null;
        };

        rig.Core.BackupFolderPressed();
        rig.Pump();

        Assert.NotNull(underTheDialog);
        Assert.False(underTheDialog.StartAgainEnabled);
        Assert.False(underTheDialog.CheckForUpdatesEnabled);
        Assert.False(underTheDialog.ResetPasswordEnabled);
        Assert.False(underTheDialog.BackupFolderEnabled);
        Assert.Empty(rig.Server.Runs);
        Assert.Equal(checks, rig.Releases.Checks);
        Assert.Equal(0, rig.Dialogs.ResetsAsked);
        Assert.Single(rig.Dialogs.FoldersAsked);
        Assert.DoesNotContain(rig.Desktop.Notices, n => n != rig.Words(TrayWords.Stopped));
    }

    [Fact]
    public void The_same_actions_act_once_the_question_has_closed()
    {
        using var rig = Stopped();
        var checks = rig.Releases.Checks;

        PressEverything(rig);

        Assert.Single(rig.Server.Runs);
        Assert.Equal(checks + 1, rig.Releases.Checks);
        Assert.Equal(1, rig.Dialogs.ResetsAsked);
        Assert.Single(rig.Dialogs.FoldersAsked);
    }

    [Fact]
    public void Every_menu_action_while_the_server_starts_is_refused_except_open_and_quit()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();
        var checks = rig.Releases.Checks;

        Assert.False(rig.Menu.CheckForUpdatesEnabled);
        Assert.False(rig.Menu.BackupFolderEnabled);
        Assert.False(rig.Menu.ResetPasswordEnabled);
        PressEverything(rig);

        Assert.Single(rig.Server.Runs);
        Assert.Equal(checks, rig.Releases.Checks);
        Assert.Equal(0, rig.Dialogs.ResetsAsked);
        Assert.Empty(rig.Dialogs.FoldersAsked);
    }

    [Fact]
    public void Every_menu_action_while_the_tray_is_quitting_is_refused()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        rig.Run.HoldStops = true;
        rig.Core.Quit();
        rig.Pump();
        var checks = rig.Releases.Checks;

        Assert.False(rig.Menu.CheckForUpdatesEnabled);
        Assert.False(rig.Menu.BackupFolderEnabled);
        Assert.False(rig.Menu.ResetPasswordEnabled);
        PressEverything(rig);
        rig.Core.RestartToUpdate();
        rig.Core.Open();
        rig.Pump();

        Assert.Single(rig.Server.Runs);
        Assert.Equal(checks, rig.Releases.Checks);
        Assert.Equal(0, rig.Dialogs.ResetsAsked);
        Assert.Empty(rig.Dialogs.FoldersAsked);
        Assert.Single(rig.Desktop.Browser);
        Assert.Single(rig.Run.Stops);

        rig.Run.ReleaseStops();
        rig.Pump();
        Assert.Equal([("1.0.1", false)], rig.Releases.Applies);
    }

    [Fact]
    public void Every_menu_action_while_quit_waits_for_a_migration_is_refused()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();
        rig.Run.Slow();
        rig.Core.Quit();
        rig.Pump();
        Assert.Equal(ServerState.Upgrading, rig.Core.State);
        var checks = rig.Releases.Checks;

        // Quit waits, the server upgrades and has not answered.
        PressEverything(rig);

        Assert.Equal(checks, rig.Releases.Checks);
        Assert.Equal(0, rig.Dialogs.ResetsAsked);
        Assert.Empty(rig.Dialogs.FoldersAsked);
        Assert.Single(rig.Server.Runs);
        Assert.Empty(rig.Run.Stops);

        rig.Run.Answer();
        rig.Pump();
        Assert.True(rig.Desktop.Closed);
    }

    [Fact]
    public void Every_menu_action_after_quit_and_before_its_finish_runs_is_refused_on_the_quit_alone()
    {
        // Only the pending quit refuses here: the server is Running and no question is open, so Busy is false (an
        // 'or' rule's test sets up the case where only its clause is true).
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        Assert.Equal(ServerState.Running, rig.Core.State);
        var checks = rig.Releases.Checks;

        rig.Core.Quit();
        Assert.Equal(ServerState.Running, rig.Core.State);
        PressEverything(rig);

        Assert.Equal(checks, rig.Releases.Checks);
        Assert.Equal(0, rig.Dialogs.ResetsAsked);
        Assert.Empty(rig.Dialogs.FoldersAsked);
        Assert.Single(rig.Server.Runs);
    }
}
