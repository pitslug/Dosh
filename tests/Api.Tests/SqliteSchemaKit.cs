using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Budgeting.Api.Tests;

/// <summary>
/// Helpers for tests of the sqlite schema (docs/SPEC.md 4.33): the schema as sqlite itself reports it, and one row of every
/// table a model maps, written straight to a file so it can sit there while later migrations run.
/// </summary>
internal static class SqliteSchemaKit
{
    /// <summary>
    /// Every table (but EF Core's history and sqlite's own), its columns (name, type, not null, key, default), indexes (name,
    /// columns, unique, filter) and foreign keys, one line each, sorted; and the statement sqlite keeps for each table and
    /// index (quotes removed, white space collapsed), which carries what the pragmas leave out: collation, CHECK,
    /// AUTOINCREMENT, an index column's sort order.
    /// </summary>
    public static async Task<List<string>> SchemaOfAsync(SqliteConnection connection)
    {
        var lines = new List<string>();
        var tables = await ColumnAsync<string>(connection,
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT IN ('__EFMigrationsHistory', '__EFMigrationsLock')");
        foreach (var table in tables)
        {
            lines.Add($"table {table}");
            foreach (var row in await RowsAsync(connection, "SELECT name, type, [notnull], pk, dflt_value FROM pragma_table_info($t)", table))
                lines.Add($"column {table}.{row[0]} type={row[1]} notnull={row[2]} pk={row[3]} default={row[4]}");
            foreach (var row in await RowsAsync(connection, "SELECT name, [unique], origin, partial FROM pragma_index_list($t)", table))
            {
                var name = (string)row[0]!;
                var columns = await ColumnAsync<string>(connection, "SELECT name FROM pragma_index_info($t) ORDER BY seqno", name);
                var sql = (await ColumnAsync<string?>(connection, "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = $t", name)).SingleOrDefault();
                var where = sql is null ? "" : sql.IndexOf(" WHERE ", StringComparison.OrdinalIgnoreCase) is var at and >= 0 ? sql[(at + 7)..] : "";
                lines.Add($"index {table}.{name} ({string.Join(",", columns)}) unique={row[1]} origin={row[2]} partial={row[3]} filter={where}");
            }
            foreach (var row in await RowsAsync(connection, "SELECT id, seq, [table], [from], [to], on_update, on_delete FROM pragma_foreign_key_list($t)", table))
                lines.Add($"fk {table}.{row[3]} -> {row[2]}.{row[4]} seq={row[1]} update={row[5]} delete={row[6]}");
        }
        foreach (var row in await RowsAsync(connection,
                     "SELECT type, name, sql FROM sqlite_master WHERE type IN ('table', 'index') AND sql IS NOT NULL AND name NOT LIKE 'sqlite_%' AND tbl_name NOT IN ('__EFMigrationsHistory', '__EFMigrationsLock')", null))
            lines.Add($"sql {row[0]} {row[1]}: {Normalised((string)row[2]!)}");
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    private static string Normalised(string sql) =>
        string.Join(" ", sql.Replace('"', ' ').Replace('[', ' ').Replace(']', ' ').Replace('`', ' ')
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Inserts one row into every table <paramref name="model"/> maps, values chosen from each column's property type
    /// (made distinct by <paramref name="step"/>) and written through the column's own type mapping, each foreign key
    /// pointing at the row inserted into its principal table. Foreign keys are off while inserting and checked after.
    /// A migration's model records an enum stored as a word as plain text, so a column that <paramref name="current"/>
    /// (the running model) maps to an enum gets a word the app can read. Returns the tables written.
    /// </summary>
    public static async Task<IReadOnlyList<string>> InsertOneOfEachAsync(string path, IModel model, int step, IModel current)
    {
        var words = current.GetRelationalModel().Tables.SelectMany(t => t.Columns).ToDictionary(c => (c.Table.Name, c.Name));
        var tables = model.GetRelationalModel().Tables.Where(t => t.Name != "__EFMigrationsHistory").ToList();
        var values = tables.ToDictionary(t => t.Name, t => t.Columns.ToDictionary(c => c.Name,
            c => c.PropertyMappings.First().Property.ClrType == typeof(string)
                && words.TryGetValue((t.Name, c.Name), out var now) && EnumWord(now) is { } word ? word : ValueFor(c, step)));

        // Point every foreign key at its principal's row; repeat so a key that is itself a foreign key carries on.
        for (var round = 0; round < 10; round++)
        {
            var changed = false;
            foreach (var table in tables)
            foreach (var fk in table.ForeignKeyConstraints)
            for (var i = 0; i < fk.Columns.Count; i++)
            {
                var wanted = values[fk.PrincipalTable.Name][fk.PrincipalColumns[i].Name];
                if (Equals(values[table.Name][fk.Columns[i].Name], wanted)) continue;
                values[table.Name][fk.Columns[i].Name] = wanted;
                changed = true;
            }
            if (!changed) break;
        }

        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=False");
        await connection.OpenAsync();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var names = table.Columns.Select(c => $"[{c.Name}]");
            var parameters = table.Columns.Select((_, i) => $"@p{i}");
            command.CommandText = $"INSERT INTO [{table.Name}] ({string.Join(", ", names)}) VALUES ({string.Join(", ", parameters)})";
            var index = 0;
            foreach (var column in table.Columns)
            {
                var mapping = column.PropertyMappings.First().TypeMapping;
                command.Parameters.Add(mapping.CreateParameter(command, $"@p{index++}", values[table.Name][column.Name], column.IsNullable));
            }
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();

        var broken = await RowsAsync(connection, "SELECT [table], parent FROM pragma_foreign_key_check", null);
        Assert.True(broken.Count == 0, "Rows break a foreign key: " + string.Join(", ", broken.Select(r => $"{r[0]} -> {r[1]}")));
        return tables.Select(t => t.Name).ToList();
    }

    private static object? EnumWord(IColumn column)
    {
        var property = column.PropertyMappings.First().Property;
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (!type.IsEnum) return null;
        var first = Enum.GetValues(type).GetValue(0)!;
        return column.PropertyMappings.First().TypeMapping.Converter?.ConvertToProvider(first) ?? first;
    }

    private static object ValueFor(IColumn column, int step)
    {
        var property = column.PropertyMappings.First().Property;
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (type == typeof(Guid)) return Guid.NewGuid();
        if (type == typeof(string))
        {
            var text = $"s{step}";
            return property.GetMaxLength() is { } max && text.Length > max ? text[..max] : text;
        }
        // Clear of the small keys a migration seeds (the admin roster's single row).
        if (type == typeof(int)) return 1000 + step;
        if (type == typeof(long)) return 1000L + step;
        if (type == typeof(short)) return (short)(1000 + step);
        if (type == typeof(bool)) return false;
        if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 1, step, 9, 30, 0, TimeSpan.Zero);
        if (type == typeof(DateTime)) return new DateTime(2026, 1, step, 9, 30, 0, DateTimeKind.Utc);
        if (type == typeof(DateOnly)) return new DateOnly(2026, 1, step);
        if (type == typeof(byte[])) return new[] { (byte)step };
        if (type.IsEnum) return Enum.GetValues(type).GetValue(0)!;
        throw new NotSupportedException($"No test value for {type.Name} ({column.Table.Name}.{column.Name}).");
    }

    private static async Task<List<T>> ColumnAsync<T>(SqliteConnection connection, string sql, string? parameter = null) =>
        (await RowsAsync(connection, sql, parameter)).Select(r => (T)r[0]!).ToList();

    private static async Task<List<object?[]>> RowsAsync(SqliteConnection connection, string sql, string? parameter)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (parameter is not null) command.Parameters.AddWithValue("$t", parameter);
        var rows = new List<object?[]>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }
}
