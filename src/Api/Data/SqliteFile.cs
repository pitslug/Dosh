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
}
