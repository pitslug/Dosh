using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Budgeting.Api.Data;

/// <summary>
/// The one database context. Entities are not listed here: each feature adds an
/// <see cref="IEntityTypeConfiguration{TEntity}"/> in its own folder and it is picked up automatically.
/// Query with <c>db.Set&lt;T&gt;()</c>.
/// <para>
/// Budget data (every <see cref="IBudgetOwned"/> entity, docs/SPEC.md 4.10) is confined to the request's
/// <see cref="CurrentBudget"/>: one query filter reads <see cref="CurrentBudgetId"/> at query time, so with no current
/// budget every budget-data query returns nothing, never everything; and every save stamps added rows with the current
/// budget and refuses rows of any other. Never pooled: the filter depends on this instance's service.
/// </para>
/// </summary>
public class AppDbContext : DbContext
{
    private readonly CurrentBudget? _currentBudget;

    public AppDbContext(DbContextOptions<AppDbContext> options, CurrentBudget currentBudget) : this((DbContextOptions)options, currentBudget)
    {
    }

    /// <summary>For design-time tools and model tests only. A context made this way has no current budget.</summary>
    public AppDbContext(DbContextOptions<AppDbContext> options) : this((DbContextOptions)options, null)
    {
    }

    /// <summary>For <see cref="SqliteAppDbContext"/>, whose options carry its own type (docs/SPEC.md 4.33).</summary>
    protected AppDbContext(DbContextOptions options, CurrentBudget? currentBudget) : base(options) =>
        _currentBudget = currentBudget;

    /// <summary>Read by the query filter each time a query runs. <see cref="Guid.Empty"/>, which no budget has, when unset.</summary>
    public Guid CurrentBudgetId => _currentBudget?.Id ?? Guid.Empty;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        var budgetType = typeof(Budgets.Budget);
        foreach (var entity in modelBuilder.Model.GetEntityTypes().Where(e => typeof(IBudgetOwned).IsAssignableFrom(e.ClrType)).ToList())
        {
            var builder = modelBuilder.Entity(entity.ClrType);
            builder.Property(nameof(IBudgetOwned.BudgetId)).IsRequired();
            builder.HasOne(budgetType).WithMany().HasForeignKey(nameof(IBudgetOwned.BudgetId)).OnDelete(DeleteBehavior.Restrict);
            builder.HasIndex(nameof(IBudgetOwned.BudgetId));
            ConfineMethod.MakeGenericMethod(entity.ClrType).Invoke(this, [modelBuilder]);
        }
    }

    private static readonly System.Reflection.MethodInfo ConfineMethod =
        typeof(AppDbContext).GetMethod(nameof(ConfineToCurrentBudget), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private void ConfineToCurrentBudget<T>(ModelBuilder modelBuilder) where T : class, IBudgetOwned =>
        modelBuilder.Entity<T>().HasQueryFilter(e => e.BudgetId == CurrentBudgetId);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RefuseIfReadOnly();
        DetectChangesIfManual();
        StampBudget();
        BumpRevisions();
        var saved = base.SaveChanges(acceptAllChangesOnSuccess);
        HeldUnchanged.Clear();
        return saved;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RefuseIfReadOnly();
        DetectChangesIfManual();
        StampBudget();
        BumpRevisions();
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        HeldUnchanged.Clear();
        return saved;
    }

    /// <summary>
    /// A request made with an assistant's key (docs/SPEC.md 4.40) writes nothing at all, whatever a service it reached tries: a
    /// save with anything to write throws, which is a bug and a 500. The one exception is the save its categorising or approving
    /// tool was allowed (<see cref="CurrentBudget.AllowAssistantChanges"/>, 4.42): that save, once, writes only what
    /// <see cref="Assistant.AssistantChangeGuard"/> lets through. The bulk statements that go round a save are kept out of
    /// everything such a request calls by <c>BudgetFilterSourceTests</c>.
    /// </summary>
    private void RefuseIfReadOnly()
    {
        if (_currentBudget?.IsReadOnly != true) return;
        ChangeTracker.DetectChanges();
        if (_currentBudget.TakeAssistantChanges() is Guid keyId)
        {
            Assistant.AssistantChangeGuard.Require(ChangeTracker, keyId);
            return;
        }
        if (ChangeTracker.HasChanges()) throw new InvalidOperationException("This request may only read the budget.");
    }

    /// <summary>
    /// Rows held for the next save only to check and lock them (<see cref="Revisions.HoldUnchanged"/>). One whose only changed
    /// property is its revision keeps its revision; the set empties after each successful save, so a later change to the row
    /// in the same unit of work rises as usual. Compared by reference.
    /// </summary>
    public HashSet<IRevisioned> HeldUnchanged { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The revision the coming save stores for a changed row: unchanged for a hold alone, otherwise one above the revision it was read at.</summary>
    public int RevisionAfterSave(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        var revision = entry.Property(nameof(IRevisioned.Revision));
        var original = (int)revision.OriginalValue!;
        return IsHoldAlone(entry) ? original : original + 1;
    }

    private bool IsHoldAlone(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) =>
        entry.Entity is IRevisioned held && HeldUnchanged.Contains(held)
        && entry.Properties.Where(p => p.IsModified).All(p => p.Metadata.Name == nameof(IRevisioned.Revision));

    /// <summary>
    /// With automatic change detection off (the importer turns it off while it writes, SPEC 4.11 "Cost"), nothing below
    /// would see a changed property: entries are read here, and EF Core's own save detects only when it is on. One scan
    /// first makes every save see exactly what it would with detection on.
    /// </summary>
    private void DetectChangesIfManual()
    {
        if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
    }

    /// <summary>
    /// Transaction id to the revision it had when it was last removed, for rows an undo or redo adds back (docs/SPEC.md
    /// 4.14): such a row starts one above it, never at 0, so a revision only rises and an import planned against an earlier
    /// life of the id cannot write over it. Only <c>UndoService</c> fills it.
    /// </summary>
    public Dictionary<Guid, int> RestoredRevisions { get; } = new();

    /// <summary>
    /// Every changed <see cref="IRevisioned"/> row goes up by one from the revision it was loaded with (or the one a
    /// caller set as its original value). The update is sent with that original value, so if another writer changed
    /// or deleted the row in between, nothing matches and the save fails. A deleted row is checked the same way. A
    /// transaction added back by undo starts above its last revision (<see cref="RestoredRevisions"/>). A row held only to be
    /// checked (<see cref="HeldUnchanged"/>) is sent with its revision unchanged, which still checks and locks it.
    /// </summary>
    private void BumpRevisions()
    {
        foreach (var entry in ChangeTracker.Entries<IRevisioned>().Where(e => e.State == EntityState.Modified))
        {
            var revision = entry.Property(e => e.Revision);
            revision.CurrentValue = RevisionAfterSave(entry);
            revision.IsModified = true;
        }
        if (RestoredRevisions.Count == 0) return;
        foreach (var entry in ChangeTracker.Entries<Transactions.Transaction>().Where(e => e.State == EntityState.Added))
            if (RestoredRevisions.TryGetValue(entry.Entity.Id, out var last)) entry.Entity.Revision = last + 1;
    }

    /// <summary>
    /// Looks only at added, changed and deleted budget-data entries; a save with none (sign-in, users, settings) is
    /// untouched. Added rows get the current budget. With no current budget, or a row of another budget, or a row
    /// whose budget is being changed, the save throws before anything is written.
    /// </summary>
    private void StampBudget()
    {
        var entries = ChangeTracker.Entries<IBudgetOwned>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        if (entries.Count == 0) return;

        var current = CurrentBudgetId;
        if (current == Guid.Empty)
            throw new InvalidOperationException("Budget data cannot be saved without a current budget.");
        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.BudgetId == Guid.Empty) entry.Entity.BudgetId = current;
                else if (entry.Entity.BudgetId != current)
                    throw new InvalidOperationException("A row of another budget cannot be added in this request.");
                continue;
            }

            var property = entry.Property(e => e.BudgetId);
            if (property.OriginalValue != current || property.CurrentValue != current)
                throw new InvalidOperationException("A row of another budget cannot be changed in this request, and a row's budget never changes.");
        }
    }
}

public static class DatabaseSetup
{
    /// <summary>Whether <c>DB_PROVIDER</c> names sqlite (anything else is Postgres).</summary>
    public static bool IsSqlite(IConfiguration config) =>
        string.Equals(config["DB_PROVIDER"], "sqlite", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Settings: DB_PROVIDER (postgres, the default, or sqlite), then for postgres DB_HOST, DB_PORT, DB_NAME,
    /// DB_USER, DB_PASSWORD; for sqlite DB_SQLITE (a connection string). Postgres is the only supported
    /// server database; sqlite is the Windows app's (docs/SPEC.md 4.33) and the test suite's.
    /// </summary>
    public static void Configure(DbContextOptionsBuilder options, IConfiguration config)
    {
        if (IsSqlite(config))
        {
            options.UseSqlite(WithDefaultTimeout(config["DB_SQLITE"] ?? "Data Source=local.db"));
            return;
        }

        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = config["DB_HOST"] ?? "localhost",
            Port = int.TryParse(config["DB_PORT"], out var port) ? port : 5432,
            Database = config["DB_NAME"] ?? "budget",
            Username = config["DB_USER"] ?? "budget",
            Password = config["DB_PASSWORD"],
            // Npgsql 10 tries Kerberos first; with no Kerberos library in the image that writes a raw line to the log.
            GssEncryptionMode = GssEncryptionMode.Disable,
        };
        options.UseNpgsql(cs.ConnectionString);
    }

    /// <summary>
    /// The sqlite connection string with <c>Default Timeout=30</c> unless it sets a timeout of its own (docs/SPEC.md 4.33,
    /// "Several connections at once"): how long a command waits for another connection's lock before it fails as busy.
    /// </summary>
    internal static string WithDefaultTimeout(string connectionString)
    {
        var given = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        foreach (string key in given.Keys)
            if (key.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant() is "defaulttimeout" or "commandtimeout")
                return connectionString;
        return new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString) { DefaultTimeout = 30 }.ConnectionString;
    }

    /// <summary>
    /// Applies migrations on both providers (docs/SPEC.md 4.33). On Postgres it first takes a snapshot of the database when
    /// migrations are pending on one that already has some applied (<see cref="DatabaseSnapshot"/>, docs/SPEC.md 6.2). On
    /// sqlite it first refuses a file a development build made from the model (tables but no migrations history), with a
    /// fixed Error line and nothing altered, then takes the same snapshot as a file beside it (<see cref="SqliteSnapshot"/>,
    /// docs/SPEC.md 4.33); an in-memory data source never takes one. Then it sets write-ahead logging, before migrating and
    /// after the snapshot, so the copy is the file as the previous start left it (the backup that takes it reads either
    /// mode); an answer other than <c>wal</c> (<c>memory</c> in memory) stops start-up. <c>DB_SNAPSHOT</c> is read on every start, so a bad
    /// value stops it whatever the database. Returns what the start-up summary says about the database.
    /// </summary>
    public static async Task<DatabaseReady> InitialiseAsync(IServiceProvider services)
    {
        var logger = (services.GetService<ILoggerFactory>() ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
            .CreateLogger(Logging.StartupSummary.Category);
        var snapshotOn = DatabaseSnapshot.ReadSetting(services.GetService<IConfiguration>(), logger);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var description = Logging.StartupSummary.DescribeDatabase(db.Database.GetDbConnection());
        if (db.Database.IsSqlite())
        {
            // One server per file (docs/SPEC.md 4.33): held from here for the server's life, before anything reads the file,
            // so a second server never snapshots it or clears a migration lock the first holds.
            var connectionString = db.Database.GetConnectionString() ?? "";
            if (!SqliteFile.IsInMemory(connectionString))
                services.GetRequiredService<SqliteServerLock>().Take(connectionString, logger);

            await db.Database.OpenConnectionAsync();
            try
            {
                if (await SqliteFile.HasTablesWithoutHistoryAsync(db.Database.GetDbConnection(), CancellationToken.None))
                {
                    Logging.AppEvents.SqliteMadeByDevelopmentBuild(logger);
                    throw new InvalidOperationException("The sqlite database was made by a development build.");
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }

            var appliedHere = (await db.Database.GetAppliedMigrationsAsync()).ToList();
            var pendingHere = (await db.Database.GetPendingMigrationsAsync()).Count();
            var copies = new SqliteSnapshot(db, logger, services.GetService<TimeProvider>() ?? TimeProvider.System);
            var copy = await copies.BeforeMigrateAsync(snapshotOn, appliedHere, pendingHere);
            await db.Database.OpenConnectionAsync();
            try
            {
                await SqliteFile.UseWriteAheadLogAsync(db.Database.GetDbConnection(),
                    SqliteFile.IsInMemory(db.Database.GetConnectionString() ?? ""), logger, CancellationToken.None);
                await SqliteFile.ClearMigrationLockAsync(db.Database.GetDbConnection(), CancellationToken.None);
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
            // A failure leaves the copy named pending: the next start reuses it rather than taking another.
            await db.Database.MigrateAsync();
            copy = await copies.SettleAsync(copy);

            var saidHere = copy ?? (DatabaseSnapshot.ShouldTake(pendingHere, appliedHere.Count) && !snapshotOn ? DatabaseSnapshot.SwitchedOff : DatabaseSnapshot.NoneTaken);
            return new DatabaseReady(description, pendingHere, (await db.Database.GetAppliedMigrationsAsync()).LastOrDefault(), saidHere);
        }

        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var pending = (await db.Database.GetPendingMigrationsAsync()).Count();
        var snapshots = new DatabaseSnapshot(db, logger, services.GetService<TimeProvider>() ?? TimeProvider.System);
        var taken = await snapshots.BeforeMigrateAsync(snapshotOn, applied, pending);
        // A failure leaves the copy noted pending: the next start reuses it rather than taking another.
        await db.Database.MigrateAsync();
        await snapshots.SettleAsync(taken);

        var said = taken ?? (DatabaseSnapshot.ShouldTake(pending, applied.Count) ? DatabaseSnapshot.SwitchedOff : DatabaseSnapshot.NoneTaken);
        return new DatabaseReady(description, pending, (await db.Database.GetAppliedMigrationsAsync()).LastOrDefault(), said);
    }
}

/// <summary>
/// The database as the start-up summary describes it: provider and where (never a user or password), how many migrations
/// this start applied, the latest one applied to the schema (on either provider; sqlite is migrated too, docs/SPEC.md 4.33), and
/// the snapshot taken before migrating: its name (on sqlite, its file name), or none, or off (docs/SPEC.md 6.2, 4.33).
/// </summary>
public sealed record DatabaseReady(IReadOnlyDictionary<string, object?> Description, int MigrationsApplied, string? LatestMigration, string Snapshot);
