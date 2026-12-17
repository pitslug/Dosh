using Budgeting.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;

namespace Budgeting.Api.Tests;

/// <summary>Spike S0 (docs/PLAN-next.md): migration binding per context, and how EF Core begins a sqlite transaction.</summary>
public sealed class SqliteSpikeTests(ITestOutputHelper output)
{
    [Fact]
    public void The_postgres_context_lists_only_the_postgres_migrations()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new AppDbContext(options);
        var names = db.Database.GetMigrations().ToList();
        output.WriteLine($"{names.Count} migrations, first {names.First()}, last {names.Last()}");
        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, n => n.EndsWith("_SqliteInitial", StringComparison.Ordinal));
        Assert.Contains(names, n => n.EndsWith("_Initial", StringComparison.Ordinal));
    }

    [Fact]
    public void The_sqlite_context_lists_only_its_own_migration()
    {
        var options = new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite("Data Source=:memory:").Options;
        using var db = new SqliteAppDbContext(options);
        var names = db.Database.GetMigrations().ToList();
        output.WriteLine(string.Join(", ", names));
        var only = Assert.Single(names);
        Assert.EndsWith("_SqliteInitial", only, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrate_on_an_in_memory_sqlite_database_creates_the_history_table()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(connection).Options;
        await using var db = new SqliteAppDbContext(options);
        await db.Database.MigrateAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory";
        var applied = (string?)await command.ExecuteScalarAsync();
        output.WriteLine($"applied: {applied}");
        Assert.EndsWith("_SqliteInitial", applied, StringComparison.Ordinal);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task An_ef_transaction_on_sqlite_takes_the_write_lock_at_begin()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spike-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
            await using (var setup = new SqliteAppDbContext(options))
                await setup.Database.MigrateAsync();

            await using var a = new SqliteAppDbContext(options);
            await using var tx = await a.Database.BeginTransactionAsync();

            await using var b = new SqliteConnection($"Data Source={path};Default Timeout=1;Pooling=False");
            await b.OpenAsync();
            await using var write = b.CreateCommand();
            write.CommandText = "CREATE TABLE spike_probe (x INTEGER)";
            var refused = await Assert.ThrowsAsync<SqliteException>(() => write.ExecuteNonQueryAsync());
            output.WriteLine($"B refused: SqliteErrorCode {refused.SqliteErrorCode}");
            Assert.Equal(5, refused.SqliteErrorCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Control_a_deferred_transaction_lets_another_connection_write()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spike-{Guid.NewGuid():N}.db");
        try
        {
            await using var a = new SqliteConnection($"Data Source={path};Pooling=False");
            await a.OpenAsync();
            await using var tx = a.BeginTransaction(deferred: true);

            await using var b = new SqliteConnection($"Data Source={path};Default Timeout=1;Pooling=False");
            await b.OpenAsync();
            await using var write = b.CreateCommand();
            write.CommandText = "CREATE TABLE spike_probe (x INTEGER)";
            await write.ExecuteNonQueryAsync();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
