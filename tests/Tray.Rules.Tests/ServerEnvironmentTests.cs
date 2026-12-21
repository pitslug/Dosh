using Microsoft.Data.Sqlite;

namespace Budgeting.Tray.Rules.Tests;

public class ServerEnvironmentTests
{
    private static readonly string Data = Path.Combine(Path.GetTempPath(), "local", "DoshData");

    private const string Proof = "0123456789abcdef0123456789abcdef";

    // A Windows that answers every name, the ones that could bind the server elsewhere included.
    private static string? Everything(string name) => "value-of-" + name;

    private static readonly string[] ServerList =
    [
        "DB_PROVIDER", "DB_SQLITE", "DATA_DIR", "ASPNETCORE_URLS", "AllowedHosts", "TRUSTED_PROXIES", "INSTALL_KIND",
        "STOP_WHEN_STDIN_CLOSES", "HEALTH_PROOF",
    ];

    private static readonly string[] WindowsList = ["SystemRoot", "windir", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA"];

    [Fact]
    public void The_environment_is_exactly_what_windows_needs_and_the_servers_list()
    {
        var env = ServerEnvironment.For(Data, 47815, Everything, reset: null, Proof);

        Assert.Equal(WindowsList.Concat(ServerList).Order(StringComparer.Ordinal),
            env.Keys.Order(StringComparer.Ordinal));
        foreach (var name in WindowsList)
            Assert.Equal("value-of-" + name, env[name]);
    }

    [Fact]
    public void The_servers_list_has_the_specs_values()
    {
        var env = ServerEnvironment.For(Data, 47815, Everything, reset: null, Proof);

        Assert.Equal("sqlite", env["DB_PROVIDER"]);
        Assert.Equal("Data Source=" + Path.Combine(Data, "budget.db"), env["DB_SQLITE"]);
        Assert.Equal(Path.Combine(Data, "config"), env["DATA_DIR"]);
        Assert.Equal("http://127.0.0.1:47815", env["ASPNETCORE_URLS"]);
        // 127.0.0.1 only: the server listens on IPv4 alone, so another program could hold [::1] at the same port, and
        // localhost may resolve there (docs/SPEC.md 4.34).
        Assert.Equal("127.0.0.1", env["AllowedHosts"]);
        Assert.Equal(Proof, env["HEALTH_PROOF"]);
        Assert.Equal("none", env["TRUSTED_PROXIES"]);
        Assert.Equal("windows", env["INSTALL_KIND"]);
        Assert.Equal("true", env["STOP_WHEN_STDIN_CLOSES"]);
    }

    [Fact]
    public void Nothing_from_the_persons_own_environment_reaches_the_server()
    {
        var asked = new List<string>();
        string? Windows(string name)
        {
            asked.Add(name);
            return name switch
            {
                "ASPNETCORE_URLS" => "http://0.0.0.0:80",
                "Kestrel__Endpoints__X__Url" => "http://0.0.0.0:81",
                "DB_PASSWORD_FILE" => "C:/elsewhere",
                _ => Everything(name),
            };
        }

        var env = ServerEnvironment.For(Data, 47816, Windows, reset: null, Proof);

        Assert.Equal("http://127.0.0.1:47816", env["ASPNETCORE_URLS"]);
        Assert.False(env.ContainsKey("Kestrel__Endpoints__X__Url"));
        Assert.False(env.ContainsKey("DB_PASSWORD_FILE"));
        Assert.Equal(WindowsList.Order(StringComparer.Ordinal), asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_windows_variable_that_is_not_there_is_left_out()
    {
        var env = ServerEnvironment.For(Data, 47815, name => name is "TEMP" ? "t" : name is "TMP" ? "" : null, reset: null, Proof);

        Assert.Equal("t", env["TEMP"]);
        Assert.False(env.ContainsKey("TMP"));
        Assert.False(env.ContainsKey("SystemRoot"));
        Assert.Equal(ServerList.Length + 1, env.Count);
    }

    [Fact]
    public void A_reset_adds_its_two_files_and_nothing_else()
    {
        var reset = new ResetPaths(Path.Combine(Data, "config", "reset.txt"), Path.Combine(Data, "config", "reset-outcome.txt"));

        var env = ServerEnvironment.For(Data, 47815, Everything, reset, Proof);

        Assert.Equal(reset.RequestFile, env["AUTH_RESET_ADMIN_PASSWORD_FILE"]);
        Assert.Equal(reset.OutcomeFile, env["AUTH_RESET_OUTCOME_FILE"]);
        Assert.Equal(WindowsList.Length + ServerList.Length + 2, env.Count);
    }

    [Fact]
    public void A_plain_data_folder_gives_a_plain_data_source()
    {
        var plain = Path.Combine(Path.GetTempPath(), "plain");
        var env = ServerEnvironment.For(plain, 47815, Everything, reset: null, Proof);
        Assert.Equal("Data Source=" + plain + Path.DirectorySeparatorChar + "budget.db", env["DB_SQLITE"]);
    }

    [Theory]
    [InlineData("with space")]
    [InlineData("o'brien")]
    [InlineData("semi;colon")]
    [InlineData("quote\"d")]
    [InlineData("equals=sign")]
    public void Any_data_folder_reads_back_as_the_same_data_source(string folderName)
    {
        var folder = Path.Combine(Path.GetTempPath(), folderName, "DoshData");
        var env = ServerEnvironment.For(folder, 47815, Everything, reset: null, Proof);

        Assert.Equal(Path.Combine(folder, "budget.db"), new SqliteConnectionStringBuilder(env["DB_SQLITE"]).DataSource);
        Assert.Single(new SqliteConnectionStringBuilder(env["DB_SQLITE"]).Keys.Cast<string>(),
            k => new SqliteConnectionStringBuilder(env["DB_SQLITE"]).ShouldSerialize(k));
    }

    [Theory]
    [InlineData(1023)]
    [InlineData(65536)]
    public void A_port_outside_the_allowed_range_is_refused(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ServerEnvironment.For(Data, port, Everything, reset: null, Proof));
    }

    [Fact]
    public void The_update_event_s_name_is_given_to_the_server_when_the_tray_has_one()
    {
        var env = ServerEnvironment.For(Data, 47815, Everything, reset: null, Proof, updateEvent: "Local\\Dosh-update-S-1-5-21-1000");

        Assert.Equal("Local\\Dosh-update-S-1-5-21-1000", env["UPDATE_INSTALL_EVENT"]);
        Assert.Equal(WindowsList.Length + ServerList.Length + 1, env.Count);
        Assert.False(ServerEnvironment.For(Data, 47815, Everything, reset: null, Proof).ContainsKey("UPDATE_INSTALL_EVENT"));
    }

    [Fact]
    public void The_update_check_event_s_name_is_given_to_the_server_when_the_tray_has_one()
    {
        var env = ServerEnvironment.For(Data, 47815, Everything, reset: null, Proof, updateEvent: "Local\\Dosh-update-S-1-5-21-1000",
            checkEvent: "Local\\Dosh-update-check-S-1-5-21-1000");

        Assert.Equal("Local\\Dosh-update-check-S-1-5-21-1000", env["UPDATE_CHECK_EVENT"]);
        Assert.Equal(WindowsList.Length + ServerList.Length + 2, env.Count);
        Assert.False(ServerEnvironment.For(Data, 47815, Everything, reset: null, Proof, updateEvent: "Local\\Dosh-update-S-1-5-21-1000")
            .ContainsKey("UPDATE_CHECK_EVENT"));
    }

    [Fact]
    public void A_data_folder_that_is_not_a_full_path_is_refused()
    {
        Assert.Throws<ArgumentException>(() => ServerEnvironment.For("DoshData", 47815, Everything, reset: null, Proof));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    public void A_health_proof_of_any_other_shape_is_refused(string proof)
    {
        Assert.Throws<ArgumentException>(() => ServerEnvironment.For(Data, 47815, Everything, reset: null, proof));
    }
}
