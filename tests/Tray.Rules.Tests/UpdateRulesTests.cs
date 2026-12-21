using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules.Tests;

public class UpdateRulesTests
{
    [Fact]
    public void The_tray_asks_the_same_repository_the_server_does_by_default()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(dir.FullName, "src", "Api", "About", "InstallSettings.cs"));
        var match = Regex.Match(source, "DefaultRepository = \"([^\"]+)\";");
        Assert.True(match.Success, "The server's default repository constant was not found.");

        Assert.Equal(UpdateRules.Repository, match.Groups[1].Value);
        Assert.Equal("https://github.com/" + match.Groups[1].Value, UpdateRules.RepositoryUrl);
    }

    [Theory]
    [InlineData("1.0.1", "1.0.1")]
    [InlineData("0.0.1-test.2", "0.0.1-test.2")]
    [InlineData("0.0.1-test.2+abc1234", "0.0.1-test.2")]
    [InlineData("0.11.2-dev.3+abc1234", "0.11.2-dev.3")]
    [InlineData(" 1.0.0 ", "1.0.0")]
    public void The_running_version_is_the_informational_version_without_its_build_metadata(string informational, string expected)
    {
        Assert.Equal(expected, UpdateRules.RunningVersion(informational));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("+abc1234")]
    public void A_missing_informational_version_reads_as_none(string? informational)
    {
        Assert.Null(UpdateRules.RunningVersion(informational));
    }

    [Theory]
    [InlineData("0.0.1-test.2+abc", true)]
    [InlineData("1.0.1-test.42", true)]
    [InlineData("1.0.1", false)]
    [InlineData("0.11.2-dev.3+abc1234", false)]
    [InlineData(null, false)]
    public void Only_a_test_build_takes_pre_releases(string? informational, bool expected)
    {
        Assert.Equal(expected, UpdateRules.TakesPreReleases(informational));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("true", false)]
    [InlineData(" 1", false)]
    public void Only_the_exact_switch_skips_the_check(string? value, bool expected)
    {
        Assert.Equal("DOSH_NO_UPDATE_CHECK", UpdateRules.NoCheckVariable as object);
        Assert.Equal(expected, UpdateRules.SkipsCheck(value));
    }

    private const string TestBuild = "1.0.1-test.4+abc";

    [Fact]
    public void A_local_source_is_taken_only_as_a_full_path()
    {
        Assert.Equal("DOSH_UPDATE_SOURCE", UpdateRules.LocalSourceVariable as object);
        var full = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "releases"));
        Assert.Equal(full, UpdateRules.LocalSource(full, TestBuild));
        Assert.Null(UpdateRules.LocalSource(null, TestBuild));
        Assert.Null(UpdateRules.LocalSource("", TestBuild));
        Assert.Null(UpdateRules.LocalSource("releases", TestBuild));
        Assert.Null(UpdateRules.LocalSource("https://example.com/releases", TestBuild));
    }

    [Theory]
    [InlineData("1.0.1")]
    [InlineData("1.0.1+abc")]
    [InlineData("1.0.2-dev.3+abc")]
    [InlineData(null)]
    public void A_local_source_is_ignored_by_any_build_but_a_test_build(string? informational)
    {
        var full = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "releases"));
        Assert.Null(UpdateRules.LocalSource(full, informational));
    }

    [Theory]
    [InlineData(@"\\server\share\releases")]
    [InlineData("//server/share/releases")]
    [InlineData(@"\\?\UNC\server\share\releases")]
    [InlineData(@"\\.\C:\releases")]
    public void A_local_source_on_another_machine_is_refused(string value)
    {
        Assert.Null(UpdateRules.LocalSource(value, TestBuild));
    }

    [Fact]
    public void A_ready_update_is_announced_once_per_version()
    {
        Assert.True(UpdateRules.IsNewlyReady(null, "1.0.1"));
        Assert.False(UpdateRules.IsNewlyReady("1.0.1", "1.0.1"));
        Assert.True(UpdateRules.IsNewlyReady("1.0.1", "1.0.2"));
    }

    [Fact]
    public void A_downloaded_update_is_applied_at_an_ordinary_start()
    {
        Assert.True(UpdateRules.AppliesAtStart(restarted: false, hasPending: true, checksOff: false));
    }

    [Fact]
    public void A_start_with_nothing_downloaded_applies_nothing()
    {
        Assert.False(UpdateRules.AppliesAtStart(restarted: false, hasPending: false, checksOff: false));
    }

    [Fact]
    public void A_start_the_updater_made_never_applies_so_a_failed_apply_cannot_loop()
    {
        Assert.False(UpdateRules.AppliesAtStart(restarted: true, hasPending: true, checksOff: false));
    }

    [Fact]
    public void A_start_with_update_checks_off_applies_nothing()
    {
        Assert.False(UpdateRules.AppliesAtStart(restarted: false, hasPending: true, checksOff: true));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("1", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    public void Any_value_but_blank_of_the_updaters_restart_variable_marks_a_restart(string? value, bool expected)
    {
        Assert.Equal("VELOPACK_RESTART", UpdateRules.RestartedVariable as object);
        Assert.Equal(expected, UpdateRules.IsRestart(value));
    }

    [Fact]
    public void Check_for_updates_says_up_to_date_when_there_is_nothing_newer()
    {
        Assert.Equal(TrayWords.UpToDate, UpdateRules.CheckWords(UpdateCheckOutcome.UpToDate));
    }

    [Fact]
    public void Check_for_updates_says_when_the_check_failed()
    {
        Assert.Equal(TrayWords.CheckFailed, UpdateRules.CheckWords(UpdateCheckOutcome.Failed));
    }

    [Fact]
    public void Check_for_updates_says_nothing_more_for_an_update_the_check_has_just_announced()
    {
        // The ready notification has just been shown once for this version; a second would repeat it.
        Assert.Null(UpdateRules.CheckWords(UpdateCheckOutcome.NewlyReady));
    }

    [Fact]
    public void Check_for_updates_says_the_update_is_ready_again_when_it_was_announced_before()
    {
        Assert.Equal(TrayWords.UpdateReady, UpdateRules.CheckWords(UpdateCheckOutcome.StillReady));
    }

    [Fact]
    public void A_ready_update_not_yet_announced_is_newly_ready()
    {
        Assert.Equal(UpdateCheckOutcome.NewlyReady, UpdateRules.ReadyOutcome(null, "1.0.1"));
        Assert.Equal(UpdateCheckOutcome.NewlyReady, UpdateRules.ReadyOutcome("1.0.1", "1.0.2"));
    }

    [Fact]
    public void A_ready_update_already_announced_is_still_ready()
    {
        Assert.Equal(UpdateCheckOutcome.StillReady, UpdateRules.ReadyOutcome("1.0.1", "1.0.1"));
    }

    [Fact]
    public void The_deadlines_are_the_specs_figures()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), UpdateRules.CheckDeadline);
        Assert.Equal(TimeSpan.FromMinutes(30), UpdateRules.DownloadDeadline);
        var spec = File.ReadAllText(RepoFile("docs", "SPEC.md"));
        Assert.Contains("`UpdateRules.CheckDeadline`, 2 minutes", spec);
        Assert.Contains("`DownloadDeadline`, 30 minutes", spec);
    }

    [Fact]
    public async Task A_check_that_never_answers_ends_at_its_deadline_as_a_failure()
    {
        var clock = new StepClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var never = new TaskCompletionSource<string>().Task;
        var waiting = UpdateRules.Within(never, UpdateRules.CheckDeadline, clock);
        clock.Advance(UpdateRules.CheckDeadline - TimeSpan.FromSeconds(1));
        Assert.False(waiting.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => waiting);
    }

    [Fact]
    public async Task A_check_that_answers_in_time_gives_its_answer()
    {
        var clock = new StepClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        Assert.Equal("1.0.1", await UpdateRules.Within(Task.FromResult("1.0.1"), UpdateRules.CheckDeadline, clock));
    }

    [Fact]
    public void Velopacks_adapter_passes_the_download_deadline_through_and_makes_each_call_once()
    {
        // One check at a time and both deadlines are TrayUpdates' (TrayUpdatesTests). What is left in src/Tray, which has no
        // tests of its own, is the adapter: this pins that its download takes the deadline's token and that the check and
        // the download each have one caller.
        var source = File.ReadAllText(RepoFile("src", "Tray", "VelopackUpdates.cs"));
        Assert.Contains("Task DownloadAsync(IFoundUpdate found, CancellationToken token) =>", source);
        Assert.Contains("manager.DownloadUpdatesAsync(((Found)found).Info, null, token)", source);
        Assert.Single(Regex.Matches(source, @"manager\.CheckForUpdatesAsync\(").Cast<Match>());
        Assert.Single(Regex.Matches(source, @"manager\.DownloadUpdatesAsync\(").Cast<Match>());
        // The adapter is never handed out bare: every rule above is TrayUpdates'.
        Assert.Contains("new TrayUpdates(new VelopackUpdates(manager), paths.ConfigFolder, log, TimeProvider.System)", source);
    }

    [Theory]
    [InlineData("TrayCore.cs")]
    [InlineData("TrayUpdates.cs")]
    public void The_core_resumes_every_await_on_the_trays_thread(string file)
    {
        // TrayCore and TrayUpdates keep their state unlocked: every await resumes on the tray's thread through the context
        // the shell sets (a pumped queue in the tests), and work off that thread lives in a port (StopAsync, CopyAsync).
        var source = File.ReadAllText(RepoFile("src", "Tray.Rules", file));
        Assert.DoesNotContain("ConfigureAwait(false)", source);
        Assert.DoesNotContain("Task.Run", source);
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir.FullName, .. parts]);
    }
}
