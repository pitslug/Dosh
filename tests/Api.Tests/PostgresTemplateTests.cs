using System.Data.Common;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Budgeting.Api.Tests;

/// <summary>
/// On Postgres every <see cref="TestHost"/> database is a copy of one template migrated per run
/// (<see cref="PostgresTestDatabases"/>). These check the copy is what the migrations alone would build, so the speed-up
/// never changes what the Postgres run proves. Skipped unless TEST_POSTGRES is set (CI).
/// </summary>
public class PostgresTemplateTests
{
    /// <summary>Every column, index, constraint, trigger and applied migration in the public schema, one line each.</summary>
    private const string SchemaSql = """
        SELECT 'column ' || table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable || ' ' || coalesce(column_default, '')
            FROM information_schema.columns WHERE table_schema = 'public'
        UNION ALL SELECT 'index ' || indexname || ' ' || indexdef FROM pg_indexes WHERE schemaname = 'public'
        UNION ALL SELECT 'constraint ' || c.conrelid::regclass::text || ' ' || c.conname || ' ' || pg_get_constraintdef(c.oid)
            FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE n.nspname = 'public'
        UNION ALL SELECT 'trigger ' || t.tgrelid::regclass::text || ' ' || t.tgname FROM pg_trigger t
            JOIN pg_class r ON r.oid = t.tgrelid JOIN pg_namespace n ON n.oid = r.relnamespace WHERE n.nspname = 'public' AND NOT t.tgisinternal
        UNION ALL SELECT 'migration ' || "MigrationId" FROM "__EFMigrationsHistory"
        """;

    private static async Task<List<string>> SchemaAsync(DbConnection connection)
    {
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = SchemaSql;
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    [PostgresFact]
    public async Task A_host_database_has_exactly_the_schema_and_migrations_a_fresh_migration_builds()
    {
        var server = Environment.GetEnvironmentVariable("TEST_POSTGRES")!;
        var fresh = "m_" + Guid.NewGuid().ToString("N");
        var freshConnection = new NpgsqlConnectionStringBuilder(server) { Database = fresh, Pooling = false }.ConnectionString;
        List<string> expected;
        try
        {
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(freshConnection).Options))
                await db.Database.MigrateAsync();
            await using var connection = new NpgsqlConnection(freshConnection);
            expected = await SchemaAsync(connection);
        }
        finally
        {
            await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{fresh}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        using var host = new TestHost();
        List<string> actual = [];
        await host.WithDbAsync(async db => actual = await SchemaAsync(db.Database.GetDbConnection()));

        Assert.Contains(expected, line => line.StartsWith("migration ", StringComparison.Ordinal));
        Assert.Equal(expected, actual);
    }

    [PostgresFact]
    public async Task Two_hosts_never_share_a_database()
    {
        using var first = new TestHost();
        using var second = new TestHost();
        string? a = null, b = null;
        await first.WithDbAsync(async db => a = await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync());
        await second.WithDbAsync(async db => b = await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync());

        Assert.NotNull(a);
        Assert.NotEqual(a, b);
    }
}
