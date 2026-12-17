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
        Assert.Equal("HOUSEHOLDBUDGET_NO_UPDATE_CHECK", UpdateRules.NoCheckVariable as object);
        Assert.Equal(expected, UpdateRules.SkipsCheck(value));
    }

    [Fact]
    public void A_local_source_is_taken_only_as_a_full_path()
    {
        Assert.Equal("HOUSEHOLDBUDGET_UPDATE_SOURCE", UpdateRules.LocalSourceVariable as object);
        var full = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "releases"));
        Assert.Equal(full, UpdateRules.LocalSource(full));
        Assert.Null(UpdateRules.LocalSource(null));
        Assert.Null(UpdateRules.LocalSource(""));
        Assert.Null(UpdateRules.LocalSource("releases"));
        Assert.Null(UpdateRules.LocalSource("https://example.com/releases"));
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
}
