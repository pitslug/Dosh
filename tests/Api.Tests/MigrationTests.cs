using System.Reflection;
using Budgeting.Api.Budgets;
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
            // A row of every entity goes in before each migration after the first, so a migration that cannot take stored
            // rows fails here: seen on 20 December 2026 with ViewOnlyAccess's new column made NOT NULL with no default.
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
    /// <c>ViewOnlyAccess</c> (docs/SPEC.md 4.39): everyone who had a budget before it can edit it, and going back removes the
    /// view-only rows, which an earlier version would read as full access. Postgres: <c>ViewOnlyAccessMigrationTests</c>.
    /// </summary>
    [Fact]
    public async Task Sqlite_access_from_before_view_only_can_edit_and_going_back_removes_view_only_rows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"view-only-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("SqliteInitial");
            var assembly = db.GetService<IMigrationsAssembly>();
            await SqliteSchemaKit.InsertOneOfEachAsync(path, TargetModel(db, assembly, assembly.Migrations.Keys.First()), 1, db.GetService<IDesignTimeModel>().Model);

            await migrator.MigrateAsync("ViewOnlyAccess");

            var access = await db.Set<BudgetAccess>().AsNoTracking().SingleAsync();
            var invited = await db.Set<InviteBudget>().AsNoTracking().SingleAsync();
            Assert.Equal((true, true), (access.CanEdit, invited.CanEdit));

            var other = Budgeting.Api.Budgets.Budget.Create("Only looked at", DateTimeOffset.UnixEpoch);
            db.Add(other);
            db.Add(new BudgetAccess { UserId = access.UserId, BudgetId = other.Id, CanEdit = false });
            db.Add(new InviteBudget { InviteId = invited.InviteId, BudgetId = other.Id, CanEdit = false });
            await db.SaveChangesAsync();

            await migrator.MigrateAsync("SqliteInitial");

            Assert.Equal([access.Id], await db.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM \"BudgetAccess\"").ToListAsync());
            Assert.Equal([invited.Id], await db.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM \"InviteBudgets\"").ToListAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    /// <summary>
    /// The sqlite migrations build the schema the model describes (tables, columns, indexes with their filters, foreign keys).
    /// Left out, for a column a later migration adds to a table that exists: the default sqlite needs to add it, which no
    /// model carries, and that table's own statement, whose text then differs from one written in one go.
    /// </summary>
    [Fact]
    public async Task The_sqlite_migrations_build_the_schema_the_model_describes()
    {
        await using var migrated = new SqliteConnection("Data Source=:memory:");
        await migrated.OpenAsync();
        await using (var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(migrated).Options))
            await db.Database.MigrateAsync();

        await using var created = new SqliteConnection("Data Source=:memory:");
        await created.OpenAsync();
        await using (var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(created).Options))
            await db.Database.EnsureCreatedAsync();

        (string Table, string Column)[] added = [("BudgetAccess", "CanEdit"), ("InviteBudgets", "CanEdit"), ("AssistantKeys", "MayChange")];
        List<string> Comparable(List<string> schema) => schema
            .Where(line => !added.Any(a => line.StartsWith($"sql table {a.Table}:", StringComparison.Ordinal)))
            .Select(line => added.Any(a => line.StartsWith($"column {a.Table}.{a.Column} ", StringComparison.Ordinal)) ? line[..line.IndexOf(" default=", StringComparison.Ordinal)] : line)
            .ToList();
        var fromModel = Comparable(await SqliteSchemaKit.SchemaOfAsync(created));
        var fromMigration = Comparable(await SqliteSchemaKit.SchemaOfAsync(migrated));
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
