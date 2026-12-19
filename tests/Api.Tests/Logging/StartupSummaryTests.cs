using Budgeting.Api.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Budgeting.Api.Tests.Logging;

/// <summary>The start-up summary (docs/SPEC.md 6.1): what is running and where, never a database user or password.</summary>
public class StartupSummaryTests
{
    [Fact]
    public void A_postgres_database_is_described_by_host_port_and_name_only()
    {
        using var connection = new NpgsqlConnection("Host=db.invented.test;Port=5433;Database=household_db;Username=wombatuser;Password=wombat-pass-7731");

        var described = StartupSummary.DescribeDatabase(connection);
        var text = string.Join(" ", described.Select(p => $"{p.Key}={p.Value}"));

        Assert.Equal("postgres", described["Provider"]);
        Assert.Equal("db.invented.test", described["Host"]);
        Assert.Equal(5433, described["Port"]);
        Assert.Equal("household_db", described["Database"]);
        Assert.DoesNotContain("wombat", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_sqlite_database_is_described_by_its_file_only()
    {
        using var connection = new SqliteConnection("Data Source=invented.db;Password=wombat-pass-7731");

        var described = StartupSummary.DescribeDatabase(connection);

        Assert.Equal(("sqlite", "invented.db"), (described["Provider"], described["File"]));
        Assert.DoesNotContain("wombat", string.Join(" ", described.Values), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Start_up_logs_the_version_database_sign_in_methods_and_data_directory_without_the_database_credentials()
    {
        using var app = new LoggedApp(true, ("DB_USER", "wombatuser"), ("DB_PASSWORD", "wombat-pass-7731"), ("DB_HOST", "db.invented.test"),
            ("OIDC_ISSUER", "https://sign-in.invented.test/realm/one"), ("OIDC_CLIENT_ID", "invented-client"), ("OIDC_CLIENT_SECRET", "wombat-secret-9921"));
        _ = app.Client();

        var started = Assert.Single(app.Logs.Where("Started"));
        Assert.Equal(LogLevel.Information, started.Level);
        Assert.False(string.IsNullOrWhiteSpace((string?)started["Version"]));
        Assert.Equal("Dosh", started["App"]);

        var database = Assert.Single(app.Logs.Where("Database ready"));
        // The test host runs on sqlite locally and on Postgres in CI (TEST_POSTGRES); the summary describes whichever it is.
        var postgres = Environment.GetEnvironmentVariable("TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres))
        {
            Assert.Equal("sqlite", database["Provider"]);
            Assert.Equal(0, database["MigrationsApplied"]);
            // The host is an in-memory copy of the migrated template (docs/SPEC.md 4.33): nothing pending, and never a snapshot.
            Assert.Equal("none", database["Snapshot"]);
        }
        else
        {
            var real = new Npgsql.NpgsqlConnectionStringBuilder(postgres);
            Assert.Equal("postgres", database["Provider"]);
            Assert.Equal(real.Host, database["Host"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)database["Database"]));
            Assert.False(string.IsNullOrWhiteSpace((string?)database["LatestMigration"]));
            // A test host's database is a copy of the migrated template: nothing pending, so no snapshot.
            Assert.Equal("none", database["Snapshot"]);
            // The real connection's password must not be written either.
            Assert.DoesNotContain(real.Password!, app.Logs.Everything, StringComparison.Ordinal);
        }

        var signIn = Assert.Single(app.Logs.Where("Sign-in methods"));
        Assert.Equal(("on", "on", "sign-in.invented.test"), ((string?)signIn["Password"], (string?)signIn["SingleSignOn"], (string?)signIn["IssuerHost"]));

        var data = Assert.Single(app.Logs.Where("Data directory"));
        Assert.Equal("no", data["SignInKeysKept"]);

        Assert.DoesNotContain("wombat", app.Logs.Everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("realm/one", app.Logs.Everything, StringComparison.Ordinal);
    }
}
