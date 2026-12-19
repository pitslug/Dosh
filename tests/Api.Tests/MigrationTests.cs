using System.Reflection;
using Budgeting.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Budgeting.Api.Tests;

/// <summary>
/// Each provider's migrations against the model (docs/SPEC.md 4.33): Postgres's bound to <see cref="AppDbContext"/>, sqlite's
/// to <see cref="SqliteAppDbContext"/>, each snapshot equal to the model, and each sqlite migration applying to a file that
/// already holds rows.
/// </summary>
public class MigrationTests
{
    /// <summary>
    /// Fails when an entity changes without a new migration. To fix it, run from the repo root:
    /// dotnet ef migrations add NameOfChange --project src/Api --context AppDbContext --output-dir Data/Migrations
    /// </summary>
    [Fact]
    public void The_Postgres_migrations_match_the_current_model()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options;
        using var db = new AppDbContext(options);
        AssertSnapshotMatchesModel(db);
    }

    /// <summary>
    /// Fails when an entity changes without a new sqlite migration. To fix it, run from the repo root:
    /// dotnet ef migrations add NameOfChange --project src/Api --context SqliteAppDbContext --output-dir Data/Migrations/Sqlite -- --DB_PROVIDER sqlite
    /// </summary>
    [Fact]
    public void The_sqlite_migrations_match_the_current_model()
    {
        using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite("Data Source=:memory:").Options);
        AssertSnapshotMatchesModel(db);
    }

    [Fact]
    public void The_Postgres_context_lists_only_the_Postgres_migrations()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        var names = db.Database.GetMigrations().ToList();
        Assert.Contains(names, n => n.EndsWith("_Initial", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.EndsWith("_SqliteInitial", StringComparison.Ordinal));
    }

    [Fact]
    public void The_sqlite_context_lists_only_the_sqlite_migrations()
    {
        using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite("Data Source=:memory:").Options);
        var names = db.Database.GetMigrations().ToList();
        Assert.EndsWith("_SqliteInitial", names[0], StringComparison.Ordinal);
        Assert.DoesNotContain(names, n => n.EndsWith("_Initial", StringComparison.Ordinal));
    }

    /// <summary>
    /// Applies the sqlite migrations one at a time to a file, inserting one row into every table the previous migration's
    /// model maps before each later one, so a migration that cannot carry existing rows (a table rebuilt with a new column
    /// that is not null, a key that no longer holds) fails here. Then inserts once more with the last migration's model and
    /// once with the current model, and reads every entity back through the current model: that proves the inserter.
    /// </summary>
    [Fact]
    public async Task Each_sqlite_migration_applies_to_a_file_holding_every_entity()
    {
        var path = Path.Combine(Path.GetTempPath(), $"migrations-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
            await using var db = new SqliteAppDbContext(options);
            var assembly = db.GetService<IMigrationsAssembly>();
            var migrator = db.GetService<IMigrator>();
            var ids = assembly.Migrations.Keys.ToList();
            Assert.NotEmpty(ids);

            var model = db.GetService<IDesignTimeModel>().Model;
            // The insert before each migration first runs with the second sqlite migration: until then only the closing
            // inserts below run. Whoever adds that migration watches this test fail once (for example by making a new
            // column NOT NULL with no default) before trusting it.
            var step = 1;
            IModel? previous = null;
            foreach (var id in ids)
            {
                if (previous is not null) await SqliteSchemaKit.InsertOneOfEachAsync(path, previous, step++, model);
                await migrator.MigrateAsync(id);
                previous = TargetModel(db, assembly, id);
            }
            Assert.Equal(ids, await db.Database.GetAppliedMigrationsAsync());

            var written = await SqliteSchemaKit.InsertOneOfEachAsync(path, previous!, step++, model);
            var current = await SqliteSchemaKit.InsertOneOfEachAsync(path, model, step, model);
            Assert.Equal(written.Order(), current.Order());

            var read = new List<string>();
            foreach (var entity in db.Model.GetEntityTypes().Where(e => !e.IsOwned() && e.GetTableName() is not null))
            {
                var count = await (Task<int>)ReadAll.MakeGenericMethod(entity.ClrType).Invoke(null, [db])!;
                Assert.True(count >= 2, $"{entity.ClrType.Name}: {count} rows read back");
                read.Add(entity.GetTableName()!);
            }
            Assert.Equal(current.Order(), read.Distinct().Order());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    /// <summary>
    /// The first sqlite migration builds exactly the schema the development build made from the model (tables, columns,
    /// indexes with their filters, foreign keys). Kept until the second sqlite migration lands; from then on the model is
    /// the reference (docs/PLAN-next.md, Part D).
    /// </summary>
    [Fact]
    public async Task SqliteInitial_builds_the_same_schema_as_the_model_did()
    {
        await using var migrated = new SqliteConnection("Data Source=:memory:");
        await migrated.OpenAsync();
        await using (var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(migrated).Options))
            await db.Database.MigrateAsync();

        await using var created = new SqliteConnection("Data Source=:memory:");
        await created.OpenAsync();
        await using (var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(created).Options))
            await db.Database.EnsureCreatedAsync();

        var fromModel = await SqliteSchemaKit.SchemaOfAsync(created);
        var fromMigration = await SqliteSchemaKit.SchemaOfAsync(migrated);
        Assert.True(fromModel.Count > 100, $"Only {fromModel.Count} schema lines read.");
        Assert.Equal(
            string.Join(Environment.NewLine, fromModel.Except(fromMigration)),
            string.Join(Environment.NewLine, fromMigration.Except(fromModel)));
        Assert.Equal(fromModel, fromMigration);
    }

    private static readonly MethodInfo ReadAll = typeof(MigrationTests).GetMethod(nameof(ReadAllAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static async Task<int> ReadAllAsync<T>(AppDbContext db) where T : class =>
        (await db.Set<T>().IgnoreQueryFilters().AsNoTracking().ToListAsync()).Count;

    private static IModel TargetModel(DbContext db, IMigrationsAssembly assembly, string id)
    {
        var migration = assembly.CreateMigration(assembly.Migrations[id], db.Database.ProviderName!);
        return Initialised(db, migration.TargetModel!);
    }

    private static IModel Initialised(DbContext db, IModel model)
    {
        if (model is IMutableModel mutable) model = mutable.FinalizeModel();
        return db.GetService<IModelRuntimeInitializer>().Initialize(model);
    }

    private static void AssertSnapshotMatchesModel(AppDbContext db)
    {
#pragma warning disable EF1001 // Internal EF Core API: the supported way to do this arrives in EF Core 9.
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot?.Model;
        Assert.NotNull(snapshot);
        snapshot = Initialised(db, snapshot);

        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(),
            db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
#pragma warning restore EF1001

        Assert.True(differences.Count == 0,
            "The model has changed since the last migration: " + string.Join(", ", differences.Select(d => d.GetType().Name)));
    }
}
