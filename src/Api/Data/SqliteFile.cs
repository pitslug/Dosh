using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace Budgeting.Api.Data;

/// <summary>
/// What start-up asks of a sqlite database directly (docs/SPEC.md 4.33). The one file under <c>src/Api</c> allowed the
/// command API (<c>BudgetFilterSourceTests</c>); every statement here is fixed text, reads sqlite's own catalogue or sets a
/// pragma, and never touches budget data.
/// </summary>
internal static class SqliteFile
{
    /// <summary>
    /// True when the database holds a table other than sqlite's own and has no migrations history: a file a development
    /// build made from the model before sqlite had migrations. An empty file and a migrated one are both false.
    /// The connection must be open.
    /// </summary>
    public static async Task<bool> HasTablesWithoutHistoryAsync(DbConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name <> 'sqlite_sequence' AND name NOT LIKE 'sqlite_stat%')"
            + " AND NOT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory')";
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>Whether the connection string names an in-memory database: <c>:memory:</c>, or <c>Mode=Memory</c>.</summary>
    public static bool IsInMemory(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        return builder.Mode == SqliteOpenMode.Memory || string.Equals(builder.DataSource, ":memory:", StringComparison.Ordinal);
    }


    /// <summary>
    /// Whether <c>PRAGMA journal_mode=WAL</c> answered as it must (docs/SPEC.md 4.33, "Several connections at once"):
    /// <c>wal</c> for a file, <c>memory</c> for an in-memory data source (which cannot change mode), case ignored.
    /// </summary>
    public static bool JournalModeAccepted(string? answer, bool inMemory) =>
        string.Equals(answer, inMemory ? "memory" : "wal", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Sets write-ahead logging, which the file keeps, and judges the answer with <see cref="JournalModeAccepted"/>; any
    /// other answer is the fixed Error event and a throw, so start-up stops. The connection must be open.
    /// </summary>
    public static async Task UseWriteAheadLogAsync(DbConnection connection, bool inMemory, ILogger logger, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL";
        var answer = await command.ExecuteScalarAsync(ct) as string;
        if (JournalModeAccepted(answer, inMemory)) return;
        Logging.AppEvents.SqliteJournalModeRefused(logger);
        throw new InvalidOperationException("The sqlite database did not take write-ahead logging.");
    }

    /// <summary>
    /// The clean stop (docs/SPEC.md 4.33): writes everything in the <c>-wal</c> into the file and empties it
    /// (<c>wal_checkpoint(TRUNCATE)</c>) on a fresh connection of its own, then closes every pooled connection, so the last
    /// one to close removes the <c>-wal</c>. Does nothing for an in-memory data source, and answers true. Answers false when
    /// the checkpoint could not finish (its result row's first column, busy, is not zero: a reader or writer was still
    /// open), which leaves recent changes in the <c>-wal</c>.
    /// </summary>
    public static bool CheckpointAndRelease(string connectionString)
    {
        if (IsInMemory(connectionString)) return true;
        var own = new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;
        bool finished;
        using (var connection = new SqliteConnection(own))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            using var result = command.ExecuteReader();
            finished = result.Read() && result.GetInt64(0) == 0;
        }
        SqliteConnection.ClearAllPools();
        return finished;
    }
}
