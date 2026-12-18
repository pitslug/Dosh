namespace Budgeting.Tray.Rules.Tests;

/// <summary>Backups (docs/SPEC.md 4.34 "Backups"), through <see cref="TrayCore"/>.</summary>
public class TrayCoreBackupTests
{
    private static string FolderIn(TrayRig rig, string name) => Path.Combine(rig.Folder.Path, name);

    [Fact]
    public void A_due_copy_is_taken_once_the_server_answers_and_never_before()
    {
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with { BackupFolder = folder });

        rig.Begin();
        Assert.Empty(rig.Copier.Folders);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal([folder], rig.Copier.Folders);
        Assert.Equal(TrayRig.StartTime, rig.Settings.LastBackupAt);
    }

    [Fact]
    public void A_copy_is_not_taken_again_until_24_hours_have_passed()
    {
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with { BackupFolder = folder });
        rig.BeginRunning();

        rig.Clock.Advance(TimeSpan.FromHours(24));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Single(rig.Copier.Folders);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Equal(2, rig.Copier.Folders.Count);
    }

    [Fact]
    public void A_folder_chosen_while_a_copy_runs_is_copied_into_once_that_copy_ends()
    {
        using var rig = TrayRig.Settled();
        var first = FolderIn(rig, "a");
        var second = FolderIn(rig, "b");
        rig.SettingsFile.Update(s => s with { BackupFolder = first });
        rig.Copier.Hold = true;
        rig.BeginRunning();
        Assert.Equal([first], rig.Copier.Folders);

        rig.Dialogs.Folder = _ => second;
        rig.Core.BackupFolderPressed();
        rig.Pump();

        // The picker opens at the folder set now; the copy into it waits for the one under way.
        Assert.Equal([first], rig.Dialogs.FoldersAsked);
        Assert.Equal(second, rig.Settings.BackupFolder);
        Assert.Equal([first], rig.Copier.Folders);

        rig.Copier.Release(saved: true);
        rig.Pump();

        Assert.Equal([first, second], rig.Copier.Folders);
    }

    [Fact]
    public void A_folder_chosen_while_the_server_is_stopped_is_copied_into_once_it_answers()
    {
        using var rig = TrayRig.Settled(settings: s => s with { LastBackupAt = TrayRig.StartTime.AddHours(-1) });
        var folder = FolderIn(rig, "a");
        rig.Server.FailNextStart = TrayRig.CannotStart();
        rig.Begin();
        Assert.Equal(ServerState.Stopped, rig.Core.State);

        rig.Dialogs.Folder = _ => folder;
        rig.Core.BackupFolderPressed();
        rig.Pump();
        Assert.Empty(rig.Copier.Folders);

        rig.Core.StartAgain();
        rig.Pump();
        rig.Run.Answer();
        rig.Pump();

        // Not due (the last copy is an hour old), but asked for.
        Assert.Equal([folder], rig.Copier.Folders);
    }

    [Fact]
    public void A_failing_daily_copy_is_announced_once_a_day_and_the_menu_says_so_until_a_copy_succeeds()
    {
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with { BackupFolder = folder });
        rig.Copier.Result = false;
        rig.BeginRunning();

        Assert.Equal([TrayWords.BackupFailedNotice], rig.Desktop.Notices);
        Assert.True(rig.Settings.LastBackupFailed);
        Assert.True(rig.Menu.LastBackupFailedVisible);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Equal(2, rig.Copier.Folders.Count);
        Assert.Single(rig.Desktop.Notices);

        rig.Clock.Advance(TimeSpan.FromHours(23));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Equal([TrayWords.BackupFailedNotice, TrayWords.BackupFailedNotice], rig.Desktop.Notices);

        rig.Copier.Result = true;
        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.False(rig.Settings.LastBackupFailed);
        Assert.False(rig.Menu.LastBackupFailedVisible);
    }

    [Fact]
    public void A_failed_copy_into_a_folder_just_chosen_is_announced_at_once()
    {
        using var rig = TrayRig.Settled();
        rig.SettingsFile.Update(s => s with { BackupFolder = FolderIn(rig, "a") });
        rig.Copier.Result = false;
        rig.BeginRunning();
        Assert.Single(rig.Desktop.Notices);

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        rig.Dialogs.Folder = _ => FolderIn(rig, "b");
        rig.Core.BackupFolderPressed();
        rig.Pump();

        Assert.Equal([TrayWords.BackupFailedNotice, TrayWords.BackupFailedNotice], rig.Desktop.Notices);
    }

    [Fact]
    public void No_copy_is_taken_without_an_install_id()
    {
        using var rig = TrayRig.Settled();
        rig.SettingsFile.Update(s => s with { BackupFolder = FolderIn(rig, "a"), InstallId = null });
        rig.BeginRunning();

        Assert.Empty(rig.Copier.Folders);
    }
}
