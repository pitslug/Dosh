using Microsoft.Data.Sqlite;
using static Budgeting.Tray.Rules.Tests.BackupsTests;

namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// A test that proves something only on Windows, where an open file cannot be moved: skipped elsewhere, run by the Windows
/// job (its filter is <c>FullyQualifiedName~WindowsOnlyTests</c>).
/// </summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "An open file can be moved on this system, so this proves nothing here. Runs in the Windows job.";
    }
}

public class BackupsWindowsOnlyTests
{
    [WindowsFact]
    public void A_copys_file_can_be_renamed_at_once()
    {
        using var folder = new TestFolder();
        var source = folder.File("budget.db");
        using (var setup = new SqliteConnection(Connection(source)))
        {
            setup.Open();
            Run(setup, "CREATE TABLE rows (n INTEGER); INSERT INTO rows VALUES (1);");
        }

        var destination = folder.File("copy.db");
        Backups.Copy(source, destination);
        File.Move(destination, folder.File("moved.db"));
        File.Move(source, folder.File("source-moved.db"));

        Assert.Equal(1, Count(folder.File("moved.db")));
    }
}
