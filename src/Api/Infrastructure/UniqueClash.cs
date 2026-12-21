using Microsoft.Data.Sqlite;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// A unique index (or a primary key) as each database names it when it refuses a save: Postgres by the constraint's name
/// (SQLSTATE 23505), sqlite by the columns in its message ("UNIQUE constraint failed: Table.Column, ..."), with extended code
/// 2067 for a unique index and 1555 for a primary key. Described once here for both.
/// </summary>
public sealed class UniqueIndex
{
    private readonly string _postgres;
    private readonly bool _postgresPrefix;
    private readonly string _sqlite;
    private readonly int _sqliteCode;

    private UniqueIndex(string postgres, bool postgresPrefix, string sqlite, int sqliteCode)
    {
        _postgres = postgres;
        _postgresPrefix = postgresPrefix;
        _sqlite = sqlite;
        _sqliteCode = sqliteCode;
    }

    /// <summary>A unique index: its name as the migration gives it, and the text of its columns in sqlite's message.</summary>
    public static UniqueIndex Named(string postgresName, string sqliteColumns) => new(postgresName, false, sqliteColumns, 2067);

    /// <summary>A primary key: its constraint's name, and the text of its columns in sqlite's message.</summary>
    public static UniqueIndex PrimaryKey(string postgresName, string sqliteColumns) => new(postgresName, false, sqliteColumns, 1555);

    /// <summary>Every unique index on <paramref name="table"/>: a name starting <c>IX_{table}_</c>, or the table in sqlite's message.</summary>
    public static UniqueIndex AnyOn(string table) => new($"IX_{table}_", true, $"{table}.", 2067);

    internal bool Refused(Exception e) => e switch
    {
        Npgsql.PostgresException { SqlState: "23505", ConstraintName: { } name } =>
            _postgresPrefix ? name.StartsWith(_postgres, StringComparison.Ordinal) : name == _postgres,
        SqliteException sqlite => sqlite.SqliteExtendedErrorCode == _sqliteCode && sqlite.Message.Contains(_sqlite, StringComparison.Ordinal),
        _ => false,
    };
}

/// <summary>Which unique index refused a save.</summary>
public static class UniqueClash
{
    /// <summary>
    /// True when one of <paramref name="indexes"/> refused the save. The whole chain of inner exceptions is searched, the
    /// exception itself included, since EF Core and the provider each wrap it. Any other refusal is not recognised.
    /// </summary>
    public static bool On(Exception? e, params UniqueIndex[] indexes) => On(e, (IReadOnlyList<UniqueIndex>)indexes);

    /// <inheritdoc cref="On(Exception?, UniqueIndex[])"/>
    public static bool On(Exception? e, IReadOnlyList<UniqueIndex> indexes)
    {
        for (; e is not null; e = e.InnerException)
            foreach (var index in indexes)
                if (index.Refused(e)) return true;
        return false;
    }
}
