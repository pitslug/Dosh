using System.Globalization;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// The tray's own log, <c>logs\tray-&lt;yyyyMMdd&gt;.log</c> (docs/SPEC.md 4.34). Lines are fixed words, ids, counts and
/// exception type names only: never a password, a reset file's contents, a username or a path (a path carries the
/// Windows account's name).
/// </summary>
internal sealed class TrayLog(string logsFolder) : ITrayLog
{
    private readonly object gate = new();

    public string Folder => logsFolder;

    public void Write(string line)
    {
        lock (gate)
        {
            var now = DateTime.Now;
            try
            {
                // Shared for reading and writing: Velopack's hooks write here from a process of their own while the tray
                // may be writing too.
                using var file = new FileStream(Path.Combine(logsFolder, LogFiles.TrayLog(now)), FileMode.Append,
                    FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(file);
                writer.Write(now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes the tray's and the server's logs older than 14 days; nothing else.</summary>
    public void Prune()
    {
        string[] files;
        try { files = Directory.GetFiles(logsFolder); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        var deleted = 0;
        foreach (var file in LogFiles.ToDelete(files, DateTime.Today))
        {
            try { File.Delete(file); deleted++; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (deleted > 0) Write("Old logs deleted: " + deleted.ToString(CultureInfo.InvariantCulture) + ".");
    }
}
