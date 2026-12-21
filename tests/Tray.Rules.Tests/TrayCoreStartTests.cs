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

        var expected = ServerEnvironment.For(rig.Folder.Path, Ports.First, _ => null, reset: null, rig.Run.Proof!);
        Assert.Equal(expected.OrderBy(x => x.Key), rig.Run.Environment.OrderBy(x => x.Key));
    }

    [Fact]
    public void Each_start_gives_the_server_a_new_health_proof_and_waits_for_an_answer_carrying_it()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        var first = rig.Run;
        first.ExitOnItsOwn(1);
        rig.Pump();
        var second = rig.Run;

        Assert.NotSame(first, second);
        Assert.Matches("^[0-9a-f]{32}\\z", first.Proof!);
        Assert.Equal(first.Proof, first.Environment[ServerEnvironment.HealthProofVariable]);
        Assert.Equal(second.Proof, second.Environment[ServerEnvironment.HealthProofVariable]);
        Assert.NotEqual(first.Proof, second.Proof);
    }

    [Fact]
    public void A_second_start_asking_to_open_opens_the_pages_now_or_once_the_server_answers()
    {
        using var rig = TrayRig.Settled(atSignIn: true);
        rig.Begin();

        rig.Core.OpenEventSignalled();
        rig.Pump();
        Assert.Empty(rig.Desktop.Browser);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal([Ports.First], rig.Desktop.Browser);

        rig.Core.OpenEventSignalled();
        rig.Pump();
        Assert.Equal([Ports.First, Ports.First], rig.Desktop.Browser);
    }

    [Fact]
    public void A_second_start_while_stopped_starts_the_server_again_and_opens_the_pages_once_it_answers()
    {
        using var rig = TrayRig.Settled(atSignIn: true);
        rig.Begin();
        rig.Run.ExitOnItsOwn(1); // never answered: stopped
        rig.Pump();
        Assert.Equal(ServerState.Stopped, rig.Core.State);

        rig.Core.OpenEventSignalled();
        rig.Pump();
        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.Equal(ServerState.Starting, rig.Core.State);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal([Ports.First], rig.Desktop.Browser);
    }

    [Fact]
    public void A_second_start_while_stopped_and_busy_says_busy()
    {
        using var rig = TrayRig.Settled(atSignIn: true);
        rig.Begin();
        rig.Run.ExitOnItsOwn(1);
        rig.Pump();
        rig.Dialogs.Folder = _ =>
        {
            rig.Core.OpenEventSignalled();
            rig.Pump();
            return null;
        };

        rig.Core.BackupFolderPressed();
        rig.Pump();

        Assert.Single(rig.Server.Runs);
        Assert.Equal(rig.Words(TrayWords.Busy), rig.Desktop.Notices[^1]);
    }

    [Fact]
    public void The_tray_stops_taking_open_requests_once_it_leaves_and_takes_them_again_after_a_failed_restart_to_update()
    {
        using var rig = TrayRig.Settled();
        rig.Releases.Newer = "1.0.1";
        rig.BeginRunning();
        Assert.Empty(rig.Desktop.OpenRequests);
        rig.Releases.FailApplies = new InvalidOperationException();

        rig.Core.RestartToUpdate();
        rig.Pump();

        Assert.Equal([false, true], rig.Desktop.OpenRequests);
        Assert.False(rig.Desktop.Closed);

        rig.Core.Quit();
        rig.Pump();
        Assert.Equal([false, true, false], rig.Desktop.OpenRequests);
    }

    [Fact]
    public void Windows_ending_the_session_stops_open_requests_too()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.SessionEnded();

        Assert.Equal([false], rig.Desktop.OpenRequests);
    }

    [Fact]
    public void A_second_start_asking_to_open_while_the_tray_leaves_opens_nothing()
    {
        using var rig = TrayRig.Settled(atSignIn: true);
        rig.Begin();
        rig.Core.Quit();
        rig.Pump();

        rig.Core.OpenEventSignalled();
        rig.Run.Answer();
        rig.Pump();

        Assert.Empty(rig.Desktop.Browser);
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

    [Fact]
    public void A_quit_that_closes_the_first_start_backup_question_leaves_it_to_be_asked_at_the_next_start()
    {
        // Owner, 18 December 2026: closing the question by quitting is not an answer.
        using var rig = new TrayRig();
        rig.Dialogs.Question = (_, _) =>
        {
            rig.Core.Quit();
            return -1;
        };
        rig.BeginRunning();

        Assert.Single(rig.Dialogs.Questions);
        Assert.False(rig.Settings.FirstStartDone);
        Assert.Empty(rig.Dialogs.FoldersAsked);
        Assert.Null(rig.Settings.BackupFolder);
    }

    [Fact]
    public void A_quit_that_closes_the_backup_question_with_no_documents_folder_leaves_it_to_be_asked_again()
    {
        using var rig = new TrayRig(noDocuments: true);
        rig.Dialogs.Question = (_, _) =>
        {
            rig.Core.Quit();
            return -1;
        };
        rig.BeginRunning();

        Assert.Equal(TrayWords.BackupAsk, Assert.Single(rig.Dialogs.Questions).Text);
        Assert.False(rig.Settings.FirstStartDone);
        Assert.Empty(rig.Dialogs.FoldersAsked);
    }

    [Fact]
    public void Use_another_port_with_none_free_says_so_and_asks_again()
    {
        using var rig = TrayRig.Settled();
        for (var port = Ports.First; port <= Ports.Last; port++) rig.Desktop.Taken.Add(port);
        var asked = 0;
        rig.Dialogs.Port = _ => ++asked == 1 ? PortChoice.UseAnotherPort : PortChoice.Closed;

        rig.Begin();

        Assert.Equal(2, rig.Dialogs.PortsAsked.Count);
        Assert.Equal([string.Format(TrayWords.NoFreePort, Ports.First, Ports.Last)], rig.Desktop.Notices);
        Assert.Equal(Ports.First, rig.Settings.Port);
        Assert.Equal(ServerState.Stopped, rig.Core.State);
    }

    [Fact]
    public void Use_another_port_after_the_shown_port_was_freed_says_nothing_false_and_starts_on_it()
    {
        // NextFree never offers the shown port, so "every port is in use" is said only while that one is taken too.
        using var rig = TrayRig.Settled();
        for (var port = Ports.First; port <= Ports.Last; port++) rig.Desktop.Taken.Add(port);
        rig.Dialogs.Port = shown =>
        {
            rig.Desktop.Taken.Remove(shown);
            return PortChoice.UseAnotherPort;
        };

        rig.Begin();

        Assert.Empty(rig.Desktop.Notices);
        Assert.Single(rig.Dialogs.PortsAsked);
        Assert.Equal(Ports.First, rig.Run.Port);
    }

    [Fact]
    public void A_failed_restart_to_update_that_closed_the_backup_question_asks_it_again_when_the_server_answers()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.FailApplies = new InvalidOperationException();
        var asked = 0;
        rig.Dialogs.Question = (_, _) =>
        {
            if (++asked > 1) return 2; // Not now
            rig.Core.RestartToUpdate();
            return -1;
        };

        rig.BeginRunning();
        Assert.Equal(1, asked);
        Assert.False(rig.Settings.FirstStartDone);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal(2, rig.Dialogs.Questions.Count);
        Assert.True(rig.Settings.FirstStartDone);
    }

    [Fact]
    public void A_quit_that_closes_the_folder_picker_after_choose_another_leaves_the_question_to_be_asked_again()
    {
        using var rig = new TrayRig();
        rig.Dialogs.Question = (_, _) => 1; // Choose another…
        rig.Dialogs.Folder = _ =>
        {
            rig.Core.Quit();
            return null;
        };

        rig.BeginRunning();

        Assert.Single(rig.Dialogs.FoldersAsked);
        Assert.False(rig.Settings.FirstStartDone);
        Assert.Null(rig.Settings.BackupFolder);
    }

    [Fact]
    public void A_leave_that_has_already_finished_when_the_question_returns_still_does_not_count_as_an_answer()
    {
        // In Windows a posted finish can run inside the closing question's own message loop: a failed Restart to
        // update can be over, its flags clear again, before the question returns.
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.FailApplies = new InvalidOperationException();
        var asked = 0;
        rig.Dialogs.Question = (_, _) =>
        {
            if (++asked > 1) return 2;
            rig.Core.RestartToUpdate();
            rig.Pump();
            return -1;
        };

        rig.BeginRunning();

        Assert.Equal(1, asked);
        Assert.False(rig.Settings.FirstStartDone);
    }

    [Fact]
    public void A_folder_chosen_after_a_failed_restart_to_update_is_an_answer()
    {
        // Windows' own folder picker is not one of the tray's forms, so Restart to update does not close it: a folder
        // the person then picks answers the question, whatever left meanwhile.
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.FailApplies = new InvalidOperationException();
        var chosen = Path.Combine(rig.Folder.Path, "Backups");
        rig.Dialogs.Question = (_, _) => 1; // Choose another…
        rig.Dialogs.Folder = _ =>
        {
            rig.Core.RestartToUpdate();
            rig.Pump();
            return chosen;
        };

        rig.BeginRunning();

        Assert.Equal(chosen, rig.Settings.BackupFolder);
        Assert.True(rig.Settings.FirstStartDone);
    }
}
