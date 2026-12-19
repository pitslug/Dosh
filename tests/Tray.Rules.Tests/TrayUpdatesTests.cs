namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// The tray's update checks (docs/SPEC.md 4.35) over a release source the test holds: one at a time, each within its
/// deadlines, <c>update.json</c>, the ready announcement once per version, and applying.
/// </summary>
public class TrayUpdatesTests
{
    private static string UpdateFile(TrayRig rig) => Path.Combine(rig.ConfigFolder, UpdateState.FileName);

    private static UpdateCheckOutcome Check(TrayRig rig)
    {
        var check = rig.Updates.CheckAsync();
        rig.Pump();
        return Done(check);
    }

    /// <summary>The outcome of a task the pumped thread has finished; never waits.</summary>
    private static T Done<T>(Task<T> task)
    {
        Assert.True(task.IsCompletedSuccessfully);
#pragma warning disable xUnit1031 // finished already: nothing is waited for
        return task.Result;
#pragma warning restore xUnit1031
    }

    [Fact]
    public void A_check_while_one_runs_gets_that_checks_outcome_and_asks_the_releases_once()
    {
        using var rig = new TrayRig();
        rig.Releases.HoldChecks = true;

        var first = rig.Updates.CheckAsync();
        var second = rig.Updates.CheckAsync();
        rig.Pump();
        Assert.True(rig.Updates.IsChecking);
        Assert.Same(first, second);

        rig.Releases.ReleaseChecks();
        rig.Pump();

        Assert.False(rig.Updates.IsChecking);
        Assert.Equal(UpdateCheckOutcome.UpToDate, Done(first));
        Assert.Equal(1, rig.Releases.Checks);

        Assert.Equal(UpdateCheckOutcome.UpToDate, Check(rig));
        Assert.Equal(2, rig.Releases.Checks);
    }

    [Fact]
    public void A_check_with_no_answer_by_its_deadline_fails_and_the_next_check_starts_afresh()
    {
        using var rig = new TrayRig();
        rig.Releases.HoldChecks = true;
        var check = rig.Updates.CheckAsync();
        rig.Pump();

        rig.Clock.Advance(UpdateRules.CheckDeadline - TimeSpan.FromTicks(1));
        rig.Pump();
        Assert.False(check.IsCompleted);

        rig.Clock.Advance(TimeSpan.FromTicks(1));
        rig.Pump();

        Assert.Equal(UpdateCheckOutcome.Failed, Done(check));
        Assert.False(rig.Updates.IsChecking);
        Assert.Contains("The update check failed: TimeoutException.", rig.Log.Lines);

        rig.Releases.HoldChecks = false;
        rig.Releases.Newer = "1.0.1";
        Assert.Equal(UpdateCheckOutcome.NewlyReady, Check(rig));
        Assert.Equal(2, rig.Releases.Checks);
    }

    [Fact]
    public void A_download_is_cancelled_at_its_deadline_and_the_check_fails()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.HoldDownloads = true;
        var check = rig.Updates.CheckAsync();
        rig.Pump();
        var token = Assert.Single(rig.Releases.DownloadTokens);

        rig.Clock.Advance(UpdateRules.DownloadDeadline - TimeSpan.FromTicks(1));
        rig.Pump();
        Assert.False(token.IsCancellationRequested);
        Assert.False(check.IsCompleted);

        rig.Clock.Advance(TimeSpan.FromTicks(1));
        rig.Pump();

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(UpdateCheckOutcome.Failed, Done(check));
        Assert.False(rig.Updates.IsReady);
    }

    [Fact]
    public void A_downloaded_update_is_ready_written_for_the_server_and_announced_once_per_version()
    {
        using var rig = new TrayRig();
        var announced = 0;
        rig.Updates.Ready += () => announced++;
        rig.Releases.Newer = "1.0.1";

        Assert.Equal(UpdateCheckOutcome.NewlyReady, Check(rig));
        Assert.True(rig.Updates.IsReady);
        Assert.Contains("\"1.0.1\"", File.ReadAllText(UpdateFile(rig)));
        Assert.Equal(1, announced);

        Assert.Equal(UpdateCheckOutcome.StillReady, Check(rig));
        Assert.Equal(1, announced);

        rig.Releases.Newer = "1.0.2";
        Assert.Equal(UpdateCheckOutcome.NewlyReady, Check(rig));
        Assert.Contains("\"1.0.2\"", File.ReadAllText(UpdateFile(rig)));
        Assert.Equal(2, announced);
    }

    [Fact]
    public void Nothing_newer_removes_the_servers_file_and_leaves_nothing_ready()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        Check(rig);
        Assert.True(File.Exists(UpdateFile(rig)));

        rig.Releases.Newer = null;
        Assert.Equal(UpdateCheckOutcome.UpToDate, Check(rig));

        Assert.False(File.Exists(UpdateFile(rig)));
        Assert.False(rig.Updates.IsReady);
        Assert.False(rig.Updates.ApplyAndExit());
        Assert.Empty(rig.Releases.Applies);
    }

    [Fact]
    public void Nothing_newer_but_an_update_already_downloaded_is_ready()
    {
        using var rig = new TrayRig();
        rig.Releases.PendingRestart = new FakeReleases.Ready("1.0.1");

        Assert.Equal(UpdateCheckOutcome.NewlyReady, Check(rig));

        Assert.True(rig.Updates.IsReady);
        Assert.Empty(rig.Releases.DownloadTokens);
        Assert.True(rig.Updates.ApplyAndRestart(openBrowser: true));
        Assert.Equal([("1.0.1", true)], rig.Releases.Applies);
    }

    [Fact]
    public void A_check_that_throws_at_once_answers_failed_and_never_throws()
    {
        using var rig = new TrayRig();
        rig.Releases.FailNextCheck = new InvalidOperationException();

        Assert.Equal(UpdateCheckOutcome.Failed, Check(rig));
        Assert.Contains("The update check failed: InvalidOperationException.", rig.Log.Lines);
    }

    [Fact]
    public void A_failed_download_answers_failed()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.FailDownloads = new HttpRequestException();

        Assert.Equal(UpdateCheckOutcome.Failed, Check(rig));
        Assert.False(rig.Updates.IsReady);
    }

    [Fact]
    public void An_apply_that_cannot_start_the_updater_answers_false_and_never_throws()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        Check(rig);
        rig.Releases.FailApplies = new IOException();

        Assert.False(rig.Updates.ApplyAndExit());
        Assert.False(rig.Updates.ApplyAndRestart(openBrowser: false));
        Assert.Equal([("1.0.1", false), ("1.0.1", true)], rig.Releases.Applies);
        Assert.Equal([[], [UpdateRules.NoBrowserArgument]], rig.Releases.ApplyArguments);
        Assert.Contains("The update could not be applied: IOException.", rig.Log.Lines);
    }

    [Fact]
    public void An_update_json_that_cannot_be_written_leaves_the_update_ready()
    {
        using var rig = new TrayRig();
        // A folder by the file's name: the write fails as a held file would.
        Directory.CreateDirectory(UpdateFile(rig));
        rig.Releases.Newer = "1.0.1";

        Assert.Equal(UpdateCheckOutcome.NewlyReady, Check(rig));
        Assert.True(rig.Updates.IsReady);
        Assert.Contains(rig.Log.Lines, l => l.StartsWith("The ready update could not be written for the server: ", StringComparison.Ordinal));
    }

    // After an apply that failed (the updater started the old tray again), the update it downloaded is ready at once, so Install
    // and Restart to update work without waiting for a check (docs/SPEC.md 4.35).
    [Fact]
    public void An_update_already_downloaded_is_ready_from_the_start_and_written_for_the_server()
    {
        using var rig = new TrayRig();
        var releases = new FakeReleases { PendingRestart = new FakeReleases.Ready("1.0.1") };

        var updates = new TrayUpdates(releases, rig.ConfigFolder, rig.Log, rig.Clock);

        Assert.True(updates.IsReady);
        Assert.Equal(0, releases.Checks);
        Assert.Contains("\"1.0.1\"", File.ReadAllText(UpdateFile(rig)));
        Assert.True(updates.ApplyAndRestart(openBrowser: false));
        Assert.Equal([("1.0.1", true)], releases.Applies);
    }

    // update.json says only what this tray can apply: one left by an earlier run with nothing downloaded is removed at start.
    [Fact]
    public void With_nothing_downloaded_a_left_over_update_json_is_removed_at_the_start()
    {
        using var rig = new TrayRig();
        UpdateState.WriteReady(rig.ConfigFolder, "1.0.1");

        var updates = new TrayUpdates(new FakeReleases(), rig.ConfigFolder, rig.Log, rig.Clock);

        Assert.False(updates.IsReady);
        Assert.False(File.Exists(UpdateFile(rig)));
    }

    // Under NoUpdates (checks off, a tray Velopack did not install) the server must not offer Install from a stale file.
    [Fact]
    public void No_updates_removes_a_left_over_update_json()
    {
        using var rig = new TrayRig();
        UpdateState.WriteReady(rig.ConfigFolder, "1.0.1");

        var none = new NoUpdates(rig.ConfigFolder);

        Assert.False(File.Exists(UpdateFile(rig)));
        Assert.Null(none.ReadyVersion);
    }

    [Fact]
    public void The_ready_version_is_the_update_downloaded()
    {
        using var rig = new TrayRig();
        Assert.Null(rig.Updates.ReadyVersion);
        rig.Releases.Newer = "1.0.1";

        Check(rig);

        Assert.Equal("1.0.1", rig.Updates.ReadyVersion);
    }

    [Fact]
    public void No_updates_checks_nothing_and_applies_nothing()
    {
        var none = new NoUpdates();
        Assert.False(none.Checks);
        Assert.False(none.IsReady);
        Assert.False(none.IsChecking);
        Assert.Equal(UpdateCheckOutcome.UpToDate, Done(none.CheckAsync()));
        Assert.False(none.ApplyAndExit());
        Assert.False(none.ApplyAndRestart(openBrowser: true));
    }

    private static string? CheckFile(TrayRig rig)
    {
        var path = Path.Combine(rig.ConfigFolder, UpdateState.CheckFileName);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static (DateTimeOffset At, string Outcome) ReadCheckFile(TrayRig rig)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(CheckFile(rig) ?? throw new InvalidOperationException("No update-check.json."));
        return (doc.RootElement.GetProperty("at").GetDateTimeOffset(), doc.RootElement.GetProperty("outcome").GetString()!);
    }

    // Check for updates from the web page (docs/SPEC.md 4.36): every check ends by writing its moment (the tray's clock, as
    // it ends) and outcome for the server, after update.json.
    [Fact]
    public void Every_check_ends_by_writing_when_it_ended_and_what_it_found()
    {
        using var rig = new TrayRig();
        Assert.Null(CheckFile(rig));

        rig.Releases.HoldChecks = true;
        var check = rig.Updates.CheckAsync();
        rig.Pump();
        Assert.Null(CheckFile(rig));
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        rig.Releases.ReleaseChecks();
        rig.Pump();
        Assert.True(check.IsCompletedSuccessfully);
        Assert.Equal((rig.Clock.GetUtcNow(), "upToDate"), ReadCheckFile(rig));

        rig.Releases.Newer = "1.0.1";
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateCheckOutcome.NewlyReady, Check(rig));
        Assert.Equal((rig.Clock.GetUtcNow(), "found"), ReadCheckFile(rig));

        Assert.Equal(UpdateCheckOutcome.StillReady, Check(rig));
        Assert.Equal("found", ReadCheckFile(rig).Outcome);

        rig.Releases.FailNextCheck = new HttpRequestException("invented");
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateCheckOutcome.Failed, Check(rig));
        Assert.Equal((rig.Clock.GetUtcNow(), "failed"), ReadCheckFile(rig));
    }

    [Fact]
    public void An_outcome_that_cannot_be_written_is_logged_and_the_check_still_answers()
    {
        using var rig = new TrayRig();
        // A folder by the file's name: the write fails as a held file would.
        Directory.CreateDirectory(Path.Combine(rig.ConfigFolder, UpdateState.CheckFileName));

        Assert.Equal(UpdateCheckOutcome.UpToDate, Check(rig));
        Assert.Contains(rig.Log.Lines, l => l.StartsWith("The check's outcome could not be written for the server: ", StringComparison.Ordinal));
    }

    [Fact]
    public void No_updates_writes_no_outcome()
    {
        using var rig = new TrayRig(checksOff: true);

        Check(rig);

        Assert.Null(CheckFile(rig));
    }

    // Review, 19 December 2026: a page waiting on a check must not give up while the tray downloads. A check that finds a newer
    // version writes "downloading" before it downloads; the end is written later, with a later moment.
    [Fact]
    public void A_check_that_finds_a_newer_version_says_downloading_before_it_downloads_then_found()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.HoldDownloads = true;

        var check = rig.Updates.CheckAsync();
        rig.Pump();
        Assert.Equal((rig.Clock.GetUtcNow(), "downloading"), ReadCheckFile(rig));

        rig.Clock.Advance(TimeSpan.FromMinutes(3));
        rig.Releases.ReleaseDownload();
        rig.Pump();

        Assert.Equal(UpdateCheckOutcome.NewlyReady, Done(check));
        Assert.Equal((rig.Clock.GetUtcNow(), "found"), ReadCheckFile(rig));
    }

    [Fact]
    public void A_check_joining_one_that_is_downloading_says_downloading_again_with_a_fresh_moment()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.HoldDownloads = true;
        var first = rig.Updates.CheckAsync();
        rig.Pump();

        rig.Clock.Advance(TimeSpan.FromMinutes(4));
        var joined = rig.Updates.CheckAsync();

        Assert.Same(first, joined);
        Assert.Equal(1, rig.Releases.Checks);
        Assert.Equal((rig.Clock.GetUtcNow(), "downloading"), ReadCheckFile(rig));
    }

    [Fact]
    public void A_check_joining_one_still_reading_the_releases_writes_nothing_yet()
    {
        using var rig = new TrayRig();
        rig.Releases.HoldChecks = true;
        rig.Updates.CheckAsync();
        rig.Pump();

        rig.Updates.CheckAsync();

        Assert.Null(CheckFile(rig));
    }

    [Fact]
    public void A_download_that_fails_says_download_failed_not_failed()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.FailDownloads = new HttpRequestException();

        Assert.Equal(UpdateCheckOutcome.Failed, Check(rig));
        Assert.Equal("downloadFailed", ReadCheckFile(rig).Outcome);

        // The next check that fails before any download is a failed check again.
        rig.Releases.FailDownloads = null;
        rig.Releases.FailNextCheck = new HttpRequestException();
        Assert.Equal(UpdateCheckOutcome.Failed, Check(rig));
        Assert.Equal("failed", ReadCheckFile(rig).Outcome);
    }

    [Fact]
    public void A_download_cancelled_at_its_deadline_says_download_failed()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Releases.HoldDownloads = true;
        var check = rig.Updates.CheckAsync();
        rig.Pump();

        rig.Clock.Advance(UpdateRules.DownloadDeadline);
        rig.Pump();

        Assert.Equal(UpdateCheckOutcome.Failed, Done(check));
        Assert.Equal((rig.Clock.GetUtcNow(), "downloadFailed"), ReadCheckFile(rig));
    }

    // Review, 19 December 2026 (advisory 6): no method of TrayUpdates throws, whatever the folder's path does.
    [Fact]
    public void A_config_folder_whose_path_is_refused_never_makes_a_check_or_the_start_throw()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";

        var updates = new TrayUpdates(rig.Releases, Path.Combine(rig.ConfigFolder, "bad\0name"), rig.Log, rig.Clock);
        var check = updates.CheckAsync();
        rig.Pump();

        Assert.Equal(UpdateCheckOutcome.NewlyReady, Done(check));
        Assert.Contains(rig.Log.Lines, l => l.StartsWith("The check's outcome could not be written for the server: ", StringComparison.Ordinal));
    }

    // Second review, 19 December 2026: once the download has returned, nothing that fails after it is the download's.
    [Fact]
    public void A_failure_after_the_download_returned_is_never_recorded_as_download_failed()
    {
        using var rig = new TrayRig();
        rig.Releases.Newer = "1.0.1";
        rig.Updates.Ready += () => throw new InvalidOperationException("invented");

        Assert.Equal(UpdateCheckOutcome.Failed, Check(rig));

        Assert.Equal("failed", ReadCheckFile(rig).Outcome);
    }

    // Second review: SPEC 4.35's "never throws" holds for the start too, with an update already downloaded.
    [Fact]
    public void An_update_already_downloaded_with_a_refused_path_never_makes_the_start_throw()
    {
        using var rig = new TrayRig();
        rig.Releases.PendingRestart = new FakeReleases.Ready("1.0.1");

        var updates = new TrayUpdates(rig.Releases, Path.Combine(rig.ConfigFolder, "bad\0name"), rig.Log, rig.Clock);

        Assert.True(updates.IsReady);
        Assert.Contains(rig.Log.Lines, l => l.StartsWith("The ready update could not be written for the server: ", StringComparison.Ordinal));
    }
}
