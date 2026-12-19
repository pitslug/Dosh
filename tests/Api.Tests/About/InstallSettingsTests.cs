using Budgeting.Api.About;
using Budgeting.Api.Tests.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The install settings (docs/SPEC.md 4.36 and 6): <c>INSTALL_KIND</c> (server or windows), <c>UPDATE_CHECK</c> (on or off)
/// and <c>UPDATE_REPOSITORY</c> (owner/name), read once at start-up. A value outside its listed words stops start-up with a
/// fixed Error event naming the setting, never the value.
/// </summary>
public class InstallSettingsTests
{
    private static InstallSettings Read(params (string Key, string? Value)[] values) =>
        InstallSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build(),
            NullLogger.Instance);

    [Fact]
    public void Unset_or_empty_settings_take_a_server_with_the_check_on_against_the_projects_repository()
    {
        Assert.Equal(new InstallSettings(InstallKind.Server, true, "pitslug/Dosh"), Read());
        Assert.Equal(new InstallSettings(InstallKind.Server, true, "pitslug/Dosh"), Read(("INSTALL_KIND", " "), ("UPDATE_CHECK", ""), ("UPDATE_REPOSITORY", "  ")));
    }

    [Fact]
    public void Each_listed_word_is_read_with_case_and_spaces_ignored()
    {
        Assert.Equal(InstallKind.Windows, Read(("INSTALL_KIND", " Windows ")).Kind);
        Assert.Equal(InstallKind.Server, Read(("INSTALL_KIND", "SERVER")).Kind);
        Assert.False(Read(("UPDATE_CHECK", "Off")).UpdateCheckOn);
        Assert.True(Read(("UPDATE_CHECK", "on")).UpdateCheckOn);
        Assert.Equal("some-owner/some.repo_name-2", Read(("UPDATE_REPOSITORY", " some-owner/some.repo_name-2 ")).Repository);
    }

    [Theory]
    [InlineData("INSTALL_KIND", "docker")]
    [InlineData("INSTALL_KIND", "1")]
    [InlineData("UPDATE_CHECK", "true")]
    [InlineData("UPDATE_CHECK", "no")]
    [InlineData("UPDATE_REPOSITORY", "owner")]
    [InlineData("UPDATE_REPOSITORY", "owner/name/more")]
    [InlineData("UPDATE_REPOSITORY", "owner/na me")]
    [InlineData("UPDATE_REPOSITORY", "own.er/name")]
    [InlineData("UPDATE_REPOSITORY", "/name")]
    [InlineData("UPDATE_REPOSITORY", "owner/")]
    [InlineData("UPDATE_REPOSITORY", "owner/.")]
    [InlineData("UPDATE_REPOSITORY", "owner/..")]
    [InlineData("UPDATE_REPOSITORY", "./name")]
    [InlineData("UPDATE_REPOSITORY", "../name")]
    [InlineData("UPDATE_REPOSITORY", "owner/name?x=1")]
    [InlineData("UPDATE_REPOSITORY", "https://github.com/owner/name")]
    [InlineData("UPDATE_REPOSITORY", "ow\u00f1er/name")]
    public void A_value_outside_its_listed_words_is_refused(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => Read((key, value)));

    [Theory]
    [InlineData("INSTALL_KIND", "INSTALL_KIND must be server or windows; start-up stopped")]
    [InlineData("UPDATE_CHECK", "UPDATE_CHECK must be on or off; start-up stopped")]
    [InlineData("UPDATE_REPOSITORY", "UPDATE_REPOSITORY must be a GitHub owner and repository, as owner/name; start-up stopped")]
    public void A_bad_value_stops_start_up_with_a_fixed_error_naming_the_setting_and_never_the_value(string key, string words)
    {
        using var app = new LoggedApp(true, (key, "wombat wombat"));

        Assert.ThrowsAny<Exception>(() => app.Client());

        var errors = app.Logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.Equal(words, errors[^2].Text);
        Assert.StartsWith("The app stopped with an error.", errors[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(app.Logs.Records, r => (r.Formatted + r.Json).Contains("wombat", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_start_up_summary_says_the_install_kind_and_whether_the_check_is_on()
    {
        using var app = new LoggedApp(true, ("INSTALL_KIND", "windows"));
        _ = app.Client();

        var line = Assert.Single(app.Logs.Where("Install"));
        Assert.Equal("windows", line["InstallKind"]);
        Assert.Equal("off", line["UpdateCheck"]);
    }

    [Fact]
    public void The_start_up_summary_says_the_check_is_on_for_a_server_by_default()
    {
        using var app = new LoggedApp();
        _ = app.Client();

        var lines = app.Logs.Where("Install ").ToList();
        // Says every line recorded when it fails, so a failure under a loaded full run shows its cause.
        Assert.True(lines.Count == 1, $"Expected one Install line, found {lines.Count}. Recorded: {string.Join(" | ", app.Logs.Records.Select(r => r.Text))}");
        Assert.Equal("server", lines[0]["InstallKind"]);
        Assert.Equal("on", lines[0]["UpdateCheck"]);
    }
}
