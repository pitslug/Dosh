using Budgeting.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests;

/// <summary>
/// The sqlite databases behind <see cref="TestHost"/> (docs/SPEC.md 4.33), as <see cref="PostgresTestDatabases"/> is for
/// Postgres: the sqlite migrations run once per test run, through the app's own <see cref="DatabaseSetup.InitialiseAsync"/>,
/// into an in-memory template that stays open for the run, and every host's in-memory database is a copy of it. So start-up
/// finds nothing to apply, and every sqlite test runs on the schema that ships.
/// </summary>
internal static class SqliteTestDatabases
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static SqliteConnection? _template;

    /// <summary>Copies the migrated template into <paramref name="target"/> (open), building the template on first use.</summary>
    public static void CopyTemplateInto(SqliteConnection target)
    {
        // Test classes run in parallel: one build, and one copy at a time from the one template connection.
        Lock.Wait();
        try
        {
            _template ??= BuildTemplate();
            _template.BackupDatabase(target);
        }
        finally
        {
            Lock.Release();
        }
    }

    private static SqliteConnection BuildTemplate()
    {
        var template = new SqliteConnection("Data Source=:memory:");
        try
        {
            template.Open();
            Migrate(template);
            return template;
        }
        catch
        {
            template.Dispose();
            throw;
        }
    }

    private static void Migrate(SqliteConnection template)
    {
        var services = new ServiceCollection();
        services.AddScoped<CurrentBudget>();
        services.AddDbContext<AppDbContext, SqliteAppDbContext>(o => o.UseSqlite(template));
        var (applied, known) = Task.Run(async () =>
        {
            await using var provider = services.BuildServiceProvider();
            await DatabaseSetup.InitialiseAsync(provider);
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return ((await db.Database.GetAppliedMigrationsAsync()).ToList(), db.Database.GetMigrations().ToList());
        }).GetAwaiter().GetResult();

        // An empty or short chain would make every host's database wrong while start-up quietly tops it up.
        if (applied.Count == 0 || !applied.SequenceEqual(known))
            throw new InvalidOperationException(
                $"The sqlite test template has {applied.Count} of {known.Count} migrations applied; every host database would be wrong.");
    }
}
