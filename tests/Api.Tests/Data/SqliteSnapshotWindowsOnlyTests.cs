using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Microsoft.Data.Sqlite;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// A sqlite snapshot's copy is written through an unpooled connection (docs/SPEC.md 4.33), so the file is free the moment the
/// copy is done: on Windows a pooled connection keeps it open and the rename to its pending name would fail.
/// </summary>
public sealed class SqliteSnapshotWindowsOnlyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapshot-win-{Guid.NewGuid():N}");

    public SqliteSnapshotWindowsOnlyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [WindowsFact]
    public void A_copy_can_be_renamed_as_soon_as_it_is_written()
    {
        using var source = new SqliteConnection("Data Source=:memory:");
        source.Open();
        using (var command = source.CreateCommand())
        {
            command.CommandText = "CREATE TABLE marker (words TEXT NOT NULL); INSERT INTO marker VALUES ('copied');";
            command.ExecuteNonQuery();
        }
        var partial = Path.Combine(_dir, SqliteSnapshot.PartialNameFor("budget", DateTimeOffset.UtcNow));
        var pending = Path.Combine(_dir, SqliteSnapshot.NameFor("budget", DateTimeOffset.UtcNow, 1, SnapshotState.Pending));

        SqliteSnapshot.Copy(source, partial);
        File.Move(partial, pending);

        Assert.True(File.Exists(pending));
    }
}
