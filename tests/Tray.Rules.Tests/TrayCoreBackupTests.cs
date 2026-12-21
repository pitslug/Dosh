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
    public void A_successful_copy_records_the_folder_it_went_to()
    {
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with { BackupFolder = folder });

        rig.BeginRunning();

        Assert.Equal(folder, rig.Settings.LastBackupFolder);
    }

    [Fact]
    public void A_failed_copy_leaves_the_folder_of_the_last_copy_as_it_was()
    {
        using var rig = TrayRig.Settled();
        var first = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with { BackupFolder = first });
        rig.BeginRunning();

        rig.Copier.Result = false;
        rig.Dialogs.Folder = _ => FolderIn(rig, "b");
        rig.Core.BackupFolderPressed();
        rig.Pump();

        Assert.Equal(first, rig.Settings.LastBackupFolder);
    }

    [Fact]
    public void A_folder_chosen_and_then_quit_before_its_copy_gets_its_copy_once_the_server_answers_at_the_next_start()
    {
        // The last copy, an hour old, went to another folder: the one chosen since has none yet.
        using var rig = TrayRig.Settled(settings: s => s with
        {
            BackupFolder = Path.Combine(Path.GetTempPath(), "b"),
            LastBackupAt = TrayRig.StartTime.AddHours(-1),
            LastBackupFolder = Path.Combine(Path.GetTempPath(), "a"),
        });
        var chosen = rig.Settings.BackupFolder;

        rig.Begin();
        Assert.Empty(rig.Copier.Folders);

        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([chosen!], rig.Copier.Folders);
        Assert.Equal(chosen, rig.Settings.LastBackupFolder);
    }

    [Fact]
    public void A_start_whose_folder_had_the_last_copy_waits_for_the_24_hour_rule()
    {
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with
        {
            BackupFolder = folder,
            LastBackupAt = TrayRig.StartTime.AddHours(-1),
            // Written by another hand, with a trailing separator and other capitals: still the same folder on Windows.
            LastBackupFolder = folder.ToUpperInvariant() + Path.DirectorySeparatorChar,
        });

        rig.BeginRunning();

        Assert.Empty(rig.Copier.Folders);
    }

    [Fact]
    public void A_settings_file_from_before_the_folder_was_recorded_takes_its_copies_under_the_24_hour_rule_only()
    {
        // An existing install: copies were going to its folder, and the file names no folder for the last copy.
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "a");
        rig.SettingsFile.Update(s => s with { BackupFolder = folder, LastBackupAt = TrayRig.StartTime.AddHours(-1) });

        rig.BeginRunning();
        Assert.Empty(rig.Copier.Folders);

        rig.Clock.Advance(TimeSpan.FromHours(24));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Equal([folder], rig.Copier.Folders);
        Assert.Equal(folder, rig.Settings.LastBackupFolder);
    }

    [Fact]
    public void A_start_copy_into_a_folder_with_none_yet_that_fails_is_announced_at_once_and_is_not_retried_every_hour()
    {
        using var rig = TrayRig.Settled();
        var folder = FolderIn(rig, "b");
        rig.SettingsFile.Update(s => s with
        {
            BackupFolder = folder,
            LastBackupAt = TrayRig.StartTime.AddHours(-1),
            LastBackupFolder = FolderIn(rig, "a"),
        });
        rig.Copier.Result = false;

        rig.BeginRunning();
        Assert.Equal([folder], rig.Copier.Folders);
        Assert.Equal([TrayWords.BackupFailedNotice], rig.Desktop.Notices);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Core.Housekeep();
        rig.Pump();
        Assert.Single(rig.Copier.Folders);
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
