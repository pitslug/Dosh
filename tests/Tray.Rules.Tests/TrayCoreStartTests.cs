namespace Budgeting.Tray.Rules.Tests;

/// <summary>The tray's starts (docs/SPEC.md 4.34 "Port", "Starting and stopping", "Backups"), through <see cref="TrayCore"/>.</summary>
public class TrayCoreStartTests
{
    [Fact]
    public void A_first_start_takes_the_first_free_port_stores_it_and_opens_the_browser_once_the_server_answers()
    {
        using var rig = new TrayRig();
        rig.Desktop.Taken.Add(Ports.First);

        rig.Begin();

        Assert.Equal(Ports.First + 1, rig.Settings.Port);
        Assert.Equal("http://127.0.0.1:47816", rig.Run.Environment["ASPNETCORE_URLS"]);
        Assert.Equal(47816, rig.Run.Port);
        Assert.Equal(ServerState.Starting, rig.Core.State);
        Assert.Empty(rig.Desktop.Browser);

        rig.Run.Answer();
        rig.Pump();

        Assert.Equal(ServerState.Running, rig.Core.State);
        Assert.Equal([47816], rig.Desktop.Browser);
        Assert.Empty(rig.Dialogs.PortsAsked);
    }

    [Fact]
    public void A_start_at_sign_in_never_opens_the_browser()
    {
        using var rig = TrayRig.Settled(atSignIn: true);
        rig.BeginRunning();

        Assert.Equal(ServerState.Running, rig.Core.State);
        Assert.Empty(rig.Desktop.Browser);
    }

    [Fact]
    public void Open_while_the_server_starts_opens_the_browser_once_it_answers()
    {
        using var rig = TrayRig.Settled(atSignIn: true);
        rig.Begin();

        rig.Core.Open();
        Assert.Empty(rig.Desktop.Browser);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal([Ports.First], rig.Desktop.Browser);

        rig.Core.Open();
        Assert.Equal([Ports.First, Ports.First], rig.Desktop.Browser);
    }

    [Fact]
    public void A_taken_stored_port_is_asked_about_and_use_another_port_stores_the_next_free_one()
    {
        using var rig = TrayRig.Settled();
        rig.Desktop.Taken.Add(Ports.First);
        rig.Dialogs.Port = _ => PortChoice.UseAnotherPort;

        rig.Begin();

        Assert.Equal([Ports.First], rig.Dialogs.PortsAsked);
        Assert.Equal(Ports.First + 1, rig.Settings.Port);
        Assert.Equal(Ports.First + 1, rig.Run.Port);
    }

    [Fact]
    public void Retry_asks_again_until_the_port_is_free()
    {
        using var rig = TrayRig.Settled();
        rig.Desktop.Taken.Add(Ports.First);
        rig.Dialogs.Port = _ =>
        {
            if (rig.Dialogs.PortsAsked.Count == 2) rig.Desktop.Taken.Clear();
            return PortChoice.Retry;
        };

        rig.Begin();

        Assert.Equal([Ports.First, Ports.First], rig.Dialogs.PortsAsked);
        Assert.Equal(Ports.First, rig.Run.Port);
    }

    [Fact]
    public void Closing_the_port_question_leaves_the_server_stopped_with_start_again()
    {
        using var rig = TrayRig.Settled();
        rig.Desktop.Taken.Add(Ports.First);

        rig.Begin();

        Assert.Empty(rig.Server.Runs);
        Assert.Equal(ServerState.Stopped, rig.Core.State);
        Assert.Equal(TrayLook.Stopped, rig.Desktop.Look);
        Assert.Equal(rig.Words(TrayWords.Stopped), rig.Desktop.IconText);
        Assert.True(rig.Menu.StartAgainVisible);
        Assert.True(rig.Menu.StartAgainEnabled);

        rig.Desktop.Taken.Clear();
        rig.Core.StartAgain();
        rig.Pump();

        Assert.Single(rig.Server.Runs);
        Assert.Equal(ServerState.Starting, rig.Core.State);
        Assert.False(rig.Menu.StartAgainVisible);
    }

    [Fact]
    public void A_server_that_cannot_be_started_is_stopped_with_a_notice()
    {
        using var rig = TrayRig.Settled();
        rig.Server.FailNextStart = TrayRig.CannotStart();

        rig.Begin();

        Assert.Equal(ServerState.Stopped, rig.Core.State);
        Assert.Equal([rig.Words(TrayWords.Stopped)], rig.Desktop.Notices);
        Assert.Contains("The server could not be started: Win32Exception.", rig.Log.Lines);
    }

    [Fact]
    public void A_server_silent_for_30_seconds_shows_upgrading_until_it_answers()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();

        rig.Run.Slow();
        Assert.Equal(ServerState.Upgrading, rig.Core.State);
        Assert.Equal(TrayLook.Upgrading, rig.Desktop.Look);
        Assert.Equal(TrayWords.Upgrading, rig.Desktop.IconText);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal(ServerState.Running, rig.Core.State);
        Assert.Equal(TrayLook.Running, rig.Desktop.Look);
        Assert.Equal(TrayRig.DisplayName, rig.Desktop.IconText);
    }

    [Fact]
    public void The_server_starts_with_the_environment_the_tray_lists_and_no_reset_files()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();

        var expected = ServerEnvironment.For(rig.Folder.Path, Ports.First, _ => null, reset: null);
        Assert.Equal(expected.OrderBy(x => x.Key), rig.Run.Environment.OrderBy(x => x.Key));
    }

    [Fact]
    public void A_first_start_asks_about_backups_once_offering_documents()
    {
        using var rig = new TrayRig();
        rig.Dialogs.Question = (_, _) => 2; // Not now
        rig.BeginRunning();

        var (text, buttons) = Assert.Single(rig.Dialogs.Questions);
        Assert.Equal(string.Format(TrayWords.BackupAskDefault, InstallIds.DefaultBackupFolderShown), text);
        Assert.Equal([TrayWords.UseThisFolder, TrayWords.ChooseAnother, TrayWords.NotNow], buttons);
        Assert.True(rig.Settings.FirstStartDone);
        Assert.Null(rig.Settings.BackupFolder);
        Assert.Equal(TrayWords.BackupNotSet, rig.Menu.BackupFolderText);

        // A restart after the server exits on its own does not ask again.
        rig.Run.ExitOnItsOwn(1);
        rig.Pump();
        rig.Run.Answer();
        rig.Pump();
        Assert.Single(rig.Dialogs.Questions);
    }

    [Fact]
    public void Use_this_folder_makes_documents_backups_sets_it_and_takes_a_copy_at_once()
    {
        using var rig = new TrayRig();
        rig.Dialogs.Question = (_, _) => 0;
        rig.BeginRunning();

        var folder = Path.Combine(rig.Documents!, InstallIds.DefaultBackupFolderName);
        Assert.True(Directory.Exists(folder));
        Assert.Equal(folder, rig.Settings.BackupFolder);
        Assert.Equal([folder], rig.Copier.Folders);
        Assert.Equal(TrayWords.BackupFolder, rig.Menu.BackupFolderText);
        Assert.Equal(folder, rig.Menu.BackupFolderToolTip);
        Assert.Equal(TrayRig.StartTime, rig.Settings.LastBackupAt);
    }

    [Fact]
    public void Use_this_folder_opens_the_picker_at_documents_when_the_folder_cannot_be_made()
    {
        using var rig = new TrayRig();
        // A file where Documents should be: the folder inside it cannot be made.
        File.WriteAllText(rig.Documents!, "");
        rig.Dialogs.Question = (_, _) => 0;
        rig.BeginRunning();

        Assert.Equal([rig.Documents], rig.Dialogs.FoldersAsked);
        Assert.Null(rig.Settings.BackupFolder);
        Assert.Empty(rig.Copier.Folders);
    }

    [Fact]
    public void Choose_another_opens_the_picker_at_documents_and_the_folder_chosen_is_copied_into()
    {
        using var rig = new TrayRig();
        var chosen = Path.Combine(rig.Folder.Path, "elsewhere");
        rig.Dialogs.Question = (_, _) => 1;
        rig.Dialogs.Folder = _ => chosen;
        rig.BeginRunning();

        Assert.Equal([rig.Documents], rig.Dialogs.FoldersAsked);
        Assert.Equal(chosen, rig.Settings.BackupFolder);
        Assert.Equal([chosen], rig.Copier.Folders);
    }

    [Fact]
    public void With_no_documents_folder_the_first_start_asks_for_a_folder_instead()
    {
        using var rig = new TrayRig(noDocuments: true);
        rig.Dialogs.Question = (_, _) => 0; // Choose folder…
        rig.BeginRunning();

        var (text, buttons) = Assert.Single(rig.Dialogs.Questions);
        Assert.Equal(TrayWords.BackupAsk, text);
        Assert.Equal([TrayWords.ChooseFolder, TrayWords.NotNow], buttons);
        Assert.Equal([null], rig.Dialogs.FoldersAsked);
        Assert.True(rig.Settings.FirstStartDone);
    }

    [Fact]
    public void A_folder_the_picker_gives_that_is_not_a_full_path_is_ignored()
    {
        using var rig = TrayRig.Settled();
        rig.Dialogs.Folder = _ => "relative";
        rig.BeginRunning();

        rig.Core.BackupFolderPressed();
        rig.Pump();

        Assert.Null(rig.Settings.BackupFolder);
        Assert.Empty(rig.Copier.Folders);
    }
}
