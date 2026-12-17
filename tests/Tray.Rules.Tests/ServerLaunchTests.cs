namespace Budgeting.Tray.Rules.Tests;

public class ServerLaunchTests
{
    private static readonly string Exe = Path.Combine(Path.GetTempPath(), "app", "Budgeting.Api.exe");

    [Fact]
    public void The_server_starts_with_exactly_the_environment_given_whatever_the_tray_inherited()
    {
        var before = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        Environment.SetEnvironmentVariable("ASPNETCORE_URLS", "http://0.0.0.0:80");
        try
        {
            var env = new Dictionary<string, string> { ["ASPNETCORE_URLS"] = "http://127.0.0.1:47815", ["DB_PROVIDER"] = "sqlite" };

            var info = ServerLaunch.StartInfo(Exe, env);

            Assert.Equal(env.Keys.Order(StringComparer.Ordinal), info.Environment.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("http://127.0.0.1:47815", info.Environment["ASPNETCORE_URLS"]);
            Assert.Equal("sqlite", info.Environment["DB_PROVIDER"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_URLS", before);
        }
    }

    [Fact]
    public void The_server_runs_with_its_pipes_held_and_no_window()
    {
        var info = ServerLaunch.StartInfo(Exe, new Dictionary<string, string>());

        Assert.Equal(Exe, info.FileName);
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardInput);
        Assert.True(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.True(info.CreateNoWindow);
        Assert.Empty(info.ArgumentList);
        Assert.Equal("", info.Arguments);
    }

    [Fact]
    public void The_server_runs_from_its_own_folder_so_it_finds_its_web_client()
    {
        var info = ServerLaunch.StartInfo(Exe, new Dictionary<string, string>());
        Assert.Equal(Path.GetDirectoryName(Exe), info.WorkingDirectory);
    }

    [Fact]
    public void A_server_path_that_is_not_a_full_path_is_refused()
    {
        Assert.Throws<ArgumentException>(() => ServerLaunch.StartInfo("Budgeting.Api.exe", new Dictionary<string, string>()));
    }
}
