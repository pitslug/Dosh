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
    /// <summary>
    /// The database's encoding and collation, every extension, and in the public schema every column (with its type,
    /// length, nullability, default and identity), index, constraint, trigger, sequence and applied migration, one line
    /// each; then each table's row count, so rows carried into the template show too.
    /// </summary>
    private const string SchemaSql = """
        SELECT 'database ' || pg_encoding_to_char(encoding) || ' ' || datcollate || ' ' || datctype FROM pg_database WHERE datname = current_database()
        UNION ALL SELECT 'extension ' || extname || ' ' || extversion FROM pg_extension
        UNION ALL SELECT 'column ' || table_name || '.' || column_name || ' ' || data_type || ' ' || udt_name || ' '
                || coalesce(character_maximum_length::text, '-') || ' ' || is_nullable || ' ' || coalesce(column_default, '-') || ' '
                || is_identity || ' ' || coalesce(identity_generation, '-')
            FROM information_schema.columns WHERE table_schema = 'public'
        UNION ALL SELECT 'index ' || indexname || ' ' || indexdef FROM pg_indexes WHERE schemaname = 'public'
        UNION ALL SELECT 'constraint ' || c.conrelid::regclass::text || ' ' || c.conname || ' ' || pg_get_constraintdef(c.oid)
            FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE n.nspname = 'public'
        UNION ALL SELECT 'trigger ' || t.tgrelid::regclass::text || ' ' || t.tgname FROM pg_trigger t
            JOIN pg_class r ON r.oid = t.tgrelid JOIN pg_namespace n ON n.oid = r.relnamespace WHERE n.nspname = 'public' AND NOT t.tgisinternal
        UNION ALL SELECT 'sequence ' || sequencename || ' ' || data_type::text || ' ' || start_value || ' ' || increment_by || ' '
                || coalesce(last_value::text, '-')
            FROM pg_sequences WHERE schemaname = 'public'
        UNION ALL SELECT 'migration ' || "MigrationId" FROM "__EFMigrationsHistory"
        UNION ALL SELECT 'rows ' || table_name || ' '
                || (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', table_schema, table_name), false, true, '')))[1]::text
            FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'
        """;

    private static string Connection(string database) =>
        new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_POSTGRES")!) { Database = database, Pooling = false }.ConnectionString;

    private static async Task<List<string>> SchemaAsync(string database)
    {
        await using var connection = new NpgsqlConnection(Connection(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(SchemaSql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>Read straight from a copy no app has started on, so nothing has topped it up.</summary>
    [PostgresFact]
    public async Task A_copy_of_the_template_has_exactly_the_schema_migrations_and_rows_a_fresh_migration_builds()
    {
        var fresh = "m_" + Guid.NewGuid().ToString("N");
        var copy = "t_" + Guid.NewGuid().ToString("N");
        List<string> expected, actual;
        try
        {
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Connection(fresh)).Options))
                await db.Database.MigrateAsync();
            expected = await SchemaAsync(fresh);

            PostgresTestDatabases.Create(copy);
            actual = await SchemaAsync(copy);
        }
        finally
        {
            PostgresTestDatabases.Drop(fresh);
            PostgresTestDatabases.Drop(copy);
        }

        Assert.Contains(expected, line => line.StartsWith("migration ", StringComparison.Ordinal));
        Assert.Contains(expected, line => line.StartsWith("rows ", StringComparison.Ordinal));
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
