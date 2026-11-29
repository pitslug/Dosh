using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Budgeting.Api.Data;

/// <summary>
/// The one database context. Entities are not listed here: each feature adds an
/// <see cref="IEntityTypeConfiguration{TEntity}"/> in its own folder and it is picked up automatically.
/// Query with <c>db.Set&lt;T&gt;()</c>.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
}

public static class DatabaseSetup
{
    /// <summary>
    /// Settings: DB_PROVIDER (postgres, the default, or sqlite), then for postgres DB_HOST, DB_PORT, DB_NAME,
    /// DB_USER, DB_PASSWORD; for sqlite DB_SQLITE (a connection string). Postgres is the only supported
    /// production database. Sqlite exists so the test suite can run without a database server.
    /// </summary>
    public static void Configure(DbContextOptionsBuilder options, IConfiguration config)
    {
        if (string.Equals(config["DB_PROVIDER"], "sqlite", StringComparison.OrdinalIgnoreCase))
        {
            options.UseSqlite(config["DB_SQLITE"] ?? "Data Source=local.db");
            return;
        }

        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = config["DB_HOST"] ?? "localhost",
            Port = int.TryParse(config["DB_PORT"], out var port) ? port : 5432,
            Database = config["DB_NAME"] ?? "budget",
            Username = config["DB_USER"] ?? "budget",
            Password = config["DB_PASSWORD"],
        };
        options.UseNpgsql(cs.ConnectionString);
    }

    /// <summary>
    /// Applies migrations on Postgres. On sqlite, or before the first migration exists, creates the schema
    /// from the model.
    /// </summary>
    public static async Task InitialiseAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.IsSqlite() || !db.Database.GetMigrations().Any()) await db.Database.EnsureCreatedAsync();
        else await db.Database.MigrateAsync();
    }
}
