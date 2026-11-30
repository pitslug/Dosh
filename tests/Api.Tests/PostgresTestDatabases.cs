using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Budgeting.Api.Tests;

/// <summary>
/// The Postgres databases behind <see cref="TestHost"/>, used only when TEST_POSTGRES holds a connection string (CI).
/// <para>
/// The migrations run once per test run, through the app's own <see cref="DatabaseSetup.InitialiseAsync"/>, into a
/// template database. Every host then gets a fresh copy of it (<c>CREATE DATABASE ... TEMPLATE</c>), so each host still
/// has its own database with the real migrated schema, and the app's start-up finds nothing left to migrate. The
/// template is named for this run, takes no connections once built (a template being copied must have none), and is
/// dropped when the test process ends; a run cut short leaves only uniquely named databases behind.
/// </para>
/// <para>
/// Host connections are pooled, as the app's are in production, rather than opening a new server process per context.
/// Each host's pool is bounded and lets idle connections go after a few seconds, so the many hosts alive at once stay
/// well under the server's connection limit; the pool is cleared before the database is dropped.
/// </para>
/// Tests that build their own databases step by step (the migration tests) do not use this.
/// </summary>
internal static class PostgresTestDatabases
{
    public static string? Server { get; } =
        Environment.GetEnvironmentVariable("TEST_POSTGRES") is { } server && !string.IsNullOrWhiteSpace(server) ? server : null;

    private static readonly string TemplateName = "tpl_" + Guid.NewGuid().ToString("N");
    private static readonly Lazy<string> Template = new(BuildTemplate, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly object CreateLock = new();

    /// <summary>What a host's contexts connect with.</summary>
    public static string HostConnectionString(string database) => new NpgsqlConnectionStringBuilder(Server)
    {
        Database = database,
        Pooling = true,
        MaxPoolSize = 30,
        ConnectionIdleLifetime = 5,
        ConnectionPruningInterval = 1,
    }.ConnectionString;

    /// <summary>Creates <paramref name="database"/> as a copy of the migrated template, building the template on first use.</summary>
    public static void Create(string database)
    {
        var template = Template.Value;
        // One copy at a time: copies from one template must not overlap with anything connected to it, and this keeps
        // the server's write bursts small. A backend still leaving the template (it was just migrated) is retried.
        lock (CreateLock)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Admin($"CREATE DATABASE \"{database}\" TEMPLATE \"{template}\"");
                    return;
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && attempt < 10)
                {
                    Thread.Sleep(200 * attempt);
                }
            }
        }
    }

    /// <summary>Drops a host's database, first closing its pooled connections.</summary>
    public static void Drop(string database)
    {
        using (var connection = new NpgsqlConnection(HostConnectionString(database))) NpgsqlConnection.ClearPool(connection);
        Admin($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
    }

    private static string BuildTemplate()
    {
        // Registered first, so a build that fails part-way still leaves nothing behind.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => DropTemplate();

        // The same start-up step the app runs, against a context set up as the app sets it up. Unpooled, so no
        // connection to the template outlives the migration. Run off the caller's synchronisation context.
        var connection = new NpgsqlConnectionStringBuilder(Server) { Database = TemplateName, Pooling = false }.ConnectionString;
        var services = new ServiceCollection();
        services.AddScoped<CurrentBudget>();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connection));
        var (applied, known) = Task.Run(async () =>
        {
            await using (var provider = services.BuildServiceProvider())
                await DatabaseSetup.InitialiseAsync(provider);
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
            return ((await db.Database.GetAppliedMigrationsAsync()).ToList(), db.Database.GetMigrations().ToList());
        }).GetAwaiter().GetResult();

        // An empty or short chain would make every host's database wrong while start-up quietly tops it up.
        if (applied.Count == 0 || !applied.SequenceEqual(known))
            throw new InvalidOperationException(
                $"The test template has {applied.Count} of {known.Count} migrations applied; every host database would be wrong.");

        Admin($"ALTER DATABASE \"{TemplateName}\" WITH ALLOW_CONNECTIONS false");
        return TemplateName;
    }

    private static void DropTemplate()
    {
        // Best effort at process exit, where a throw would only hide the run's own result. The name is unique to this
        // run, so a template left behind never clashes with a later run.
        try
        {
            Admin($"DROP DATABASE IF EXISTS \"{TemplateName}\" WITH (FORCE)");
        }
        catch (NpgsqlException)
        {
        }
    }

    /// <summary>
    /// Runs one statement against the server's maintenance database. Pooled, with no session reset: these connections
    /// never change session state, and nothing may be sent ahead of CREATE or DROP DATABASE.
    /// </summary>
    private static void Admin(string sql)
    {
        var admin = new NpgsqlConnectionStringBuilder(Server)
        {
            Database = "postgres",
            Pooling = true,
            MaxPoolSize = 10,
            NoResetOnClose = true,
        }.ConnectionString;
        using var connection = new NpgsqlConnection(admin);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
