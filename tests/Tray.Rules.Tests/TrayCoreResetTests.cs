namespace Budgeting.Tray.Rules.Tests;

/// <summary>Reset password (docs/SPEC.md 4.34 "Reset password"), through <see cref="TrayCore"/>.</summary>
public class TrayCoreResetTests
{
    private const string User = "sam";
    private const string Password = "a new password";

    private static string RequestFile(TrayRig rig) => Path.Combine(rig.ConfigFolder, ResetRequest.RequestFileName);

    private static string OutcomeFile(TrayRig rig) => Path.Combine(rig.ConfigFolder, ResetRequest.OutcomeFileName);

    /// <summary>A running tray whose reset dialog asks for <see cref="User"/>, and whose reset start writes <paramref name="outcome"/>.</summary>
    private static TrayRig Resetting(string? outcome)
    {
        var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Dialogs.Reset = _ => new ResetRequest(User, Password);
        rig.Server.OnStart = run =>
        {
            if (run.Environment.ContainsKey("AUTH_RESET_ADMIN_PASSWORD_FILE") && outcome is not null)
                File.WriteAllText(OutcomeFile(rig), outcome);
        };
        return rig;
    }

    [Fact]
    public void A_reset_stops_the_server_starts_it_once_with_the_request_then_again_without_and_says_the_outcome()
    {
        using var rig = Resetting("applied");
        var before = rig.Run;

        rig.Core.ResetPressed();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], before.Stops);
        Assert.Equal(2, rig.Server.Runs.Count);
        var resetRun = rig.Run;
        Assert.Equal(RequestFile(rig), resetRun.Environment["AUTH_RESET_ADMIN_PASSWORD_FILE"]);
        Assert.Equal(OutcomeFile(rig), resetRun.Environment["AUTH_RESET_OUTCOME_FILE"]);
        var lines = File.ReadAllText(RequestFile(rig)).Split('\n');
        Assert.Equal([User, Password], lines[..2]);
        Assert.False(rig.Menu.ResetPasswordEnabled);

        resetRun.Answer();
        rig.Pump();

        Assert.Equal([ServerStops.QuitWait], resetRun.Stops);
        Assert.False(File.Exists(RequestFile(rig)));
        Assert.False(File.Exists(OutcomeFile(rig)));
        Assert.Equal(3, rig.Server.Runs.Count);
        Assert.False(rig.Run.Environment.ContainsKey("AUTH_RESET_ADMIN_PASSWORD_FILE"));
        Assert.Equal([TrayWords.ResetDone], rig.Dialogs.Told);
        Assert.Contains("The password reset's outcome: applied.", rig.Log.Lines);

        rig.Run.Answer();
        rig.Pump();
        Assert.Equal(ServerState.Running, rig.Core.State);
        Assert.True(rig.Menu.ResetPasswordEnabled);
    }

    [Theory]
    [InlineData("applied_turned_off")]
    [InlineData("applied_password_off")]
    public void A_reset_applied_that_still_cannot_sign_in_says_why_and_logs_its_word(string outcome)
    {
        using var rig = Resetting(outcome);
        rig.Core.ResetPressed();
        rig.Pump();
        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([ResetRequest.OutcomeWords(outcome, User)], rig.Dialogs.Told);
        Assert.NotEqual(TrayWords.ResetDone, rig.Dialogs.Told[0]);
        Assert.Contains("The password reset's outcome: " + outcome + ".", rig.Log.Lines);
    }

    [Fact]
    public void A_reset_for_an_unknown_user_says_no_user_has_that_name()
    {
        using var rig = Resetting("unknown_user");
        rig.Core.ResetPressed();
        rig.Pump();
        rig.Run.Answer();
        rig.Pump();

        Assert.Equal([string.Format(TrayWords.ResetUnknownUser, User)], rig.Dialogs.Told);
    }

    [Fact]
    public void A_reset_whose_server_ends_without_answering_says_it_could_not_be_set_and_starts_the_server_again()
    {
        using var rig = Resetting(outcome: null);
        rig.Core.ResetPressed();
        rig.Pump();
        var resetRun = rig.Run;

        resetRun.ExitOnItsOwn(1);
        rig.Pump();

        // The reset's own start ending is the reset's to handle: no restart notice.
        Assert.Empty(rig.Desktop.Notices);
        Assert.Equal([TrayWords.ResetFailed], rig.Dialogs.Told);
        Assert.Equal(3, rig.Server.Runs.Count);
        Assert.False(File.Exists(RequestFile(rig)));
        Assert.Contains("The password reset's outcome: no outcome file.", rig.Log.Lines);
    }

    [Fact]
    public void A_reset_closed_or_refused_by_the_dialog_changes_nothing()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();

        rig.Core.ResetPressed();
        rig.Pump();

        Assert.Equal(1, rig.Dialogs.ResetsAsked);
        Assert.Single(rig.Server.Runs);
        Assert.Empty(rig.Run.Stops);
    }

    [Fact]
    public void Reset_is_greyed_and_refused_while_the_server_starts()
    {
        using var rig = TrayRig.Settled();
        rig.Begin();

        Assert.False(rig.Menu.ResetPasswordEnabled);
        rig.Core.ResetPressed();
        rig.Pump();

        Assert.Equal(0, rig.Dialogs.ResetsAsked);
    }

    [Fact]
    public void The_reset_dialogs_ok_is_refused_with_busy_words_when_the_server_restarted_while_it_was_open()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        string? refusal = null;
        rig.Dialogs.Reset = refuseNow =>
        {
            Assert.Null(refuseNow());
            // The server exits under the dialog; the modal loop runs the restart.
            rig.Run.ExitOnItsOwn(1);
            rig.Pump();
            refusal = refuseNow();
            return null;
        };

        rig.Core.ResetPressed();
        rig.Pump();

        Assert.Equal(rig.Words(TrayWords.Busy), refusal);
        Assert.Equal(2, rig.Server.Runs.Count);
    }

    [Fact]
    public void A_request_taken_after_the_tray_became_busy_is_dropped()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Dialogs.Reset = _ =>
        {
            rig.Run.ExitOnItsOwn(1);
            rig.Pump();
            return new ResetRequest(User, Password);
        };

        rig.Core.ResetPressed();
        rig.Pump();

        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.False(File.Exists(RequestFile(rig)));
    }

    [Fact]
    public void Quit_during_a_resets_start_waits_for_the_answer_then_quits_without_the_outcome_words()
    {
        using var rig = Resetting("applied");
        rig.Core.ResetPressed();
        rig.Pump();

        rig.Core.Quit();
        rig.Pump();
        Assert.False(rig.Desktop.Closed);
        Assert.Equal(1, rig.Dialogs.ClosedAll);

        rig.Run.Answer();
        rig.Pump();

        Assert.True(rig.Desktop.Closed);
        Assert.Empty(rig.Dialogs.Told);
        Assert.Equal(2, rig.Server.Runs.Count);
        Assert.False(File.Exists(RequestFile(rig)));
        Assert.False(File.Exists(OutcomeFile(rig)));
    }
}
