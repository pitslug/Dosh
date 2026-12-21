using System.Text;
using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules.Tests;

public class AppNameTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir.FullName, .. parts]);
    }

    [Fact]
    public void The_default_is_the_servers_own_default()
    {
        var source = File.ReadAllText(RepoFile("src", "Api", "Auth", "AuthSettings.cs"));
        var match = Regex.Match(source, "DefaultAppName = \"(?<name>[^\"]*)\";");
        Assert.True(match.Success, "AuthSettings.DefaultAppName was not found.");
        Assert.Equal(AppName.Default, match.Groups["name"].Value);
    }

    [Fact]
    public void A_publish_with_no_settings_files_gives_the_default()
    {
        using var folder = new TestFolder();
        Assert.Equal(AppName.Default, AppName.FromServerFolder(folder.Path));
    }

    [Fact]
    public void A_publish_without_app_name_gives_the_default()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), "{ \"AllowedHosts\": \"*\" }");
        Assert.Equal(AppName.Default, AppName.FromServerFolder(folder.Path));
    }

    [Fact]
    public void App_name_in_appsettings_is_read_trimmed()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), "{ \"APP_NAME\": \"  Pocket Money \" }");
        Assert.Equal("Pocket Money", AppName.FromServerFolder(folder.Path));
    }

    [Fact]
    public void The_production_file_wins_over_appsettings_as_the_server_reads_them()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), "{ \"APP_NAME\": \"First\" }");
        File.WriteAllText(folder.File("appsettings.Production.json"), "{ \"APP_NAME\": \"Second\" }");
        Assert.Equal("Second", AppName.FromServerFolder(folder.Path));
    }

    [Fact]
    public void The_key_is_matched_with_case_ignored_as_configuration_does()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), "{ \"app_name\": \"Lower\" }");
        Assert.Equal("Lower", AppName.FromServerFolder(folder.Path));
    }

    [Theory]
    [InlineData("{ \"APP_NAME\": \"\" }")]
    [InlineData("{ \"APP_NAME\": \"   \" }")]
    [InlineData("{ \"APP_NAME\": 5 }")]
    [InlineData("{ \"APP_NAME\": \"\\uD800\" }")]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    public void An_empty_wrong_or_unreadable_value_gives_the_default(string json)
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), json);
        Assert.Equal(AppName.Default, AppName.FromServerFolder(folder.Path));
    }

    [Fact]
    public void Comments_trailing_commas_and_a_byte_order_mark_are_read_as_the_server_reads_them()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), "// note\n{ \"APP_NAME\": \"Marked\", }",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("Marked", AppName.FromServerFolder(folder.Path));
    }

    [Fact]
    public void A_long_name_is_cut_to_fit_the_tooltip()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("appsettings.json"), "{ \"APP_NAME\": \"" + new string('a', 200) + "\" }");
        Assert.Equal(new string('a', AppName.MaxLength), AppName.FromServerFolder(folder.Path));
    }
}

/// <summary>
/// The tray's waits for a stopping server, and the server's own stop against them (docs/SPEC.md 4.34 "Starting and
/// stopping"): the server's host gives up on its services within <c>StdinStop.ShutdownAllowance</c>, set while the tray holds
/// its input, well inside <see cref="ServerStops.QuitWait"/>, so the stop's checkpoint runs before the tray would end it.
/// </summary>
public class ServerStopsTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir.FullName, .. parts]);
    }

    [Fact]
    public void The_servers_stop_allowance_leaves_at_least_five_seconds_of_the_trays_quit_wait()
    {
        var source = File.ReadAllText(RepoFile("src", "Api", "Infrastructure", "StdinStop.cs"));
        var found = System.Text.RegularExpressions.Regex.Match(source, @"ShutdownAllowance = TimeSpan\.FromSeconds\((?<s>[0-9]+)\);");
        Assert.True(found.Success, "StdinStop.ShutdownAllowance is no longer written as whole seconds.");
        var allowance = TimeSpan.FromSeconds(int.Parse(found.Groups["s"].Value, System.Globalization.CultureInfo.InvariantCulture));

        Assert.True(allowance + TimeSpan.FromSeconds(5) <= ServerStops.QuitWait,
            $"The server may take {allowance} to stop, too close to the tray's {ServerStops.QuitWait}.");
    }

    [Fact]
    public void Quit_waits_fifteen_seconds_before_ending_the_server()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), ServerStops.QuitWait);
    }

    [Fact]
    public void A_session_end_waits_less_than_the_five_seconds_Windows_allows()
    {
        Assert.Equal(TimeSpan.FromSeconds(4), ServerStops.SessionEndWait);
        Assert.True(ServerStops.SessionEndWait < TimeSpan.FromSeconds(5));
    }
}
