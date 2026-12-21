using Microsoft.Data.Sqlite;

namespace Budgeting.Api.Data;

/// <summary>
/// One server per sqlite file (docs/SPEC.md 4.33 "The migration lock"): before start-up reads the file, snapshots it, clears
/// EF Core's migration lock or migrates it, the server opens <c>&lt;file&gt;.lock</c> beside it with no sharing and holds
/// it for its life (a singleton, released when the host is disposed, after the stop's checkpoint). A second server on the
/// same file stops start-up with a fixed Error event. Windows, or the system, lets go of the file when the process ends,
/// however it ends, so a server killed part-way never blocks the next. Nothing for an in-memory data source, and nothing on
/// Postgres.
/// </summary>
public sealed class SqliteServerLock : IDisposable
{
    private readonly object gate = new();
    private FileStream? held;

    /// <summary>The lock file beside the database a connection string names.</summary>
    public static string PathFor(string connectionString) =>
        Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource) + ".lock";

    /// <summary>
    /// Takes the lock for the database <paramref name="connectionString"/> names; when another server holds it, writes the
    /// fixed Error event and throws, so start-up stops before anything is read.
    /// </summary>
    public void Take(string connectionString, ILogger logger)
    {
        var path = PathFor(connectionString);
        lock (gate)
        {
            if (held is not null) return;
            try
            {
                held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.None);
            }
            catch (IOException ex) when (HeldElsewhere(ex))
            {
                Logging.AppEvents.SqliteHeldByAnotherServer(logger);
                throw new InvalidOperationException("Another server holds the sqlite database's lock.");
            }
        }
    }

    /// <summary>
    /// Whether opening the lock file failed because another process holds it: the system's sharing violation only (Windows
    /// <c>ERROR_SHARING_VIOLATION</c>; elsewhere the errno .NET reports for a held <c>flock</c>, EWOULDBLOCK). Anything else
    /// is a failure of its own and stops start-up as one.
    /// </summary>
    public static bool HeldElsewhere(IOException e) => OperatingSystem.IsWindows()
        ? e.HResult == unchecked((int)0x80070020)
        : e.HResult == (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD() ? 35 : 11);

    public void Dispose()
    {
        lock (gate)
        {
            held?.Dispose();
            held = null;
        }
    }
}
