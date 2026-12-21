namespace Budgeting.Tray.Rules.Tests;

public class LogFilesTests
{
    [Fact]
    public void Each_days_log_is_named_by_its_local_day()
    {
        var day = new DateTime(2026, 12, 18, 23, 59, 59);
        Assert.Equal("server-20261218.log", LogFiles.ServerLog(day));
        Assert.Equal("tray-20261218.log", LogFiles.TrayLog(day));
    }

    [Fact]
    public void Logs_older_than_14_days_are_deleted_and_nothing_else()
    {
        var today = new DateTime(2026, 12, 18, 8, 0, 0);
        string[] names =
        [
            "server-20261204.log", "tray-20261204.log", // 14 days old: kept
            "server-20261203.log", "tray-20261203.log", // 15 days old: deleted
            "server-20250101.log",
            "server-20261218.log", "tray-20261219.log",
            "other-20250101.log", "server-20250101.log.bak", "server-2025011.log", "server-20251340.log",
            "Server-20250101.log", "notes.txt",
        ];

        var deleted = LogFiles.ToDelete(names, today);

        Assert.Equal(new[] { "server-20250101.log", "server-20261203.log", "tray-20261203.log" },
            deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Logs_are_read_from_full_paths_by_their_file_names()
    {
        var path = Path.Combine(Path.GetTempPath(), "logs", "tray-20250101.log");
        Assert.Equal([path], LogFiles.ToDelete([path], new DateTime(2026, 12, 18)));
    }

    private const string Local = @"C:\Users\Someone\AppData\Local";
    private const string Profile = @"C:\Users\Someone";

    private static string? Windows(string name) => name switch
    {
        "LOCALAPPDATA" => Local,
        "USERPROFILE" => Profile,
        _ => null,
    };

    [Fact]
    public void A_server_line_names_the_accounts_folders_by_their_variables()
    {
        Assert.Equal(@"Unhandled exception at %LOCALAPPDATA%\DoshData\budget.db and %USERPROFILE%\Documents\x.db.",
            LogFiles.ForLog(@"Unhandled exception at C:\Users\Someone\AppData\Local\DoshData\budget.db and c:\users\someone\Documents\x.db.",
                Windows));
    }

    [Fact]
    public void A_folder_whose_name_only_starts_with_the_accounts_is_left_alone()
    {
        var line = @"C:\Users\Someone2\file and C:\Users\SomeoneElse";
        Assert.Equal(line, LogFiles.ForLog(line, Windows));
    }

    [Fact]
    public void The_folders_themselves_and_a_forward_slash_are_named_too()
    {
        Assert.Equal("at %USERPROFILE% and %LOCALAPPDATA%/DoshData",
            LogFiles.ForLog(@"at C:\Users\Someone and C:\Users\Someone\AppData\Local/DoshData", Windows));
    }

    [Fact]
    public void With_no_variables_a_line_is_unchanged()
    {
        var line = @"C:\Users\Someone\AppData\Local\DoshData";
        Assert.Equal(line, LogFiles.ForLog(line, _ => null));
        Assert.Equal(line, LogFiles.ForLog(line, _ => "  "));
    }
}
