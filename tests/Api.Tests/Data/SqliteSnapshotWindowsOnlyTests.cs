using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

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

    /// <summary>A file a scanner holds for a moment: the rename to the pending name waits and tries again.</summary>
    [WindowsFact]
    public async Task A_copy_held_open_for_a_moment_is_still_renamed()
    {
        var (db, snapshot) = await PreparedAsync(release: Task.Delay(TimeSpan.FromMilliseconds(100)));
        await using (db)
        {
            var taken = await snapshot.BeforeMigrateAsync(true, ["00000000000000_Earlier"], pending: 1);

            Assert.True(File.Exists(Path.Combine(_dir, "snapshots", taken!)));
        }
    }

    [WindowsFact]
    public async Task A_copy_held_open_throughout_stops_start_up()
    {
        var release = new TaskCompletionSource();
        var (db, snapshot) = await PreparedAsync(release.Task);
        try
        {
            await using (db)
                await Assert.ThrowsAsync<InvalidOperationException>(() => snapshot.BeforeMigrateAsync(true, ["00000000000000_Earlier"], pending: 1));
        }
        finally
        {
            release.SetResult();
            await _released!; // the holder has let go, so the folder can be removed
        }
    }

    private Task? _released;

    private async Task<(SqliteAppDbContext, SqliteSnapshot)> PreparedAsync(Task release)
    {
        var path = Path.Combine(_dir, "budget.db");
        var unpooled = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
        await using (var connection = new SqliteConnection(unpooled))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE marker (words TEXT NOT NULL); INSERT INTO marker VALUES ('copied');";
            await command.ExecuteNonQueryAsync();
        }
        var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(unpooled).Options);
        var snapshot = new SqliteSnapshot(db, NullLogger.Instance, TimeProvider.System)
        {
            // While the copy is written, open the partial without sharing delete (as a scanner does), and let it go later.
            WhileCopying = () =>
            {
                var partial = Directory.GetFiles(Path.Combine(_dir, "snapshots"), "*.partial").Single();
                var held = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                _released = release.ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
            },
        };
        return (db, snapshot);
    }
}
