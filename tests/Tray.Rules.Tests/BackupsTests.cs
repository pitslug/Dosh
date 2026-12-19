using Microsoft.Data.Sqlite;

namespace Budgeting.Tray.Rules.Tests;

public class BackupsTests
{
    private const string Id = "0123abcd";
    private const string Other = "fedc9876";

    [Fact]
    public void The_default_backup_folder_is_Dosh_Backups_in_the_documents_folder_windows_reports()
    {
        var documents = Path.Combine(Path.GetTempPath(), "Someone", "Documents");
        Assert.Equal(Path.Combine(documents, "Dosh Backups"), Backups.DefaultFolder(documents));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Documents")]
    public void With_no_documents_folder_or_one_that_is_not_a_full_path_there_is_no_default(string? documents)
    {
        Assert.Null(Backups.DefaultFolder(documents));
    }

    [Fact]
    public void A_copys_name_is_the_fixed_prefix_the_install_id_and_the_local_time()
    {
        Assert.Equal("Dosh-backup-0123abcd-20261218-093015.db",
            Backups.FileName(Id, new DateTime(2026, 12, 18, 9, 30, 15)));
    }

    [Fact]
    public void A_copys_name_needs_an_install_id_of_the_kept_shape()
    {
        Assert.Throws<ArgumentException>(() => Backups.FileName("ABC", new DateTime(2026, 12, 18)));
    }

    [Fact]
    public void A_copy_is_due_when_there_has_never_been_one_or_the_last_is_more_than_24_hours_old()
    {
        var now = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
        Assert.True(Backups.IsDue(null, now));
        Assert.False(Backups.IsDue(now.AddHours(-1), now));
        Assert.False(Backups.IsDue(now.AddHours(-24), now));
        Assert.True(Backups.IsDue(now.AddHours(-24).AddSeconds(-1), now));
        // A last copy dated after now (the clock was put back) is due, or no copy would be taken until then.
        Assert.True(Backups.IsDue(now.AddHours(1), now));
        Assert.True(Backups.IsDue(now.AddTicks(1), now));
        Assert.False(Backups.IsDue(now, now));
    }

    private static string Name(string id, int day, int second = 0) =>
        Backups.FileName(id, new DateTime(2026, 11, 1).AddDays(day).AddSeconds(second));

    [Fact]
    public void Retention_keeps_the_newest_14_of_this_install_and_touches_nothing_else()
    {
        var mine = Enumerable.Range(0, 20).Select(d => Name(Id, d)).ToList();
        var theirs = Enumerable.Range(0, 20).Select(d => Name(Other, d)).ToList();
        string[] unrelated =
        [
            "notes.db", "Dosh-backup-0123abcd-20261101-000000.db.partial",
            "Dosh-backup-0123abcd-2026110-000000.db", "Dosh-backup-0123abcd-20261101-000000.db.old",
            "dosh-backup-0123abcd-20261101-000000.db", "Other-backup-0123abcd-20261101-000000.db",
        ];
        var all = mine.Concat(theirs).Concat(unrelated).Reverse().ToList();

        var deleted = Backups.ToDelete(all, Id);

        Assert.Equal(mine.Take(6).Order(StringComparer.Ordinal), deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Retention_orders_by_the_stamp_in_the_name_not_by_the_order_given()
    {
        var names = new[] { Name(Id, 3), Name(Id, 1, 59) }.Concat(Enumerable.Range(4, 12).Select(d => Name(Id, d))).ToList();
        names.Add(Name(Id, 1, 58));

        Assert.Equal([Name(Id, 1, 58)], Backups.ToDelete(names, Id));
    }

    [Fact]
    public void Retention_reads_full_paths_by_their_file_names()
    {
        var folder = Path.Combine(Path.GetTempPath(), "backups");
        var paths = Enumerable.Range(0, 15).Select(d => Path.Combine(folder, Name(Id, d))).ToList();

        Assert.Equal([paths[0]], Backups.ToDelete(paths, Id));
    }

    [Fact]
    public void Fourteen_or_fewer_copies_delete_nothing()
    {
        Assert.Empty(Backups.ToDelete(Enumerable.Range(0, 14).Select(d => Name(Id, d)), Id));
    }

    [Fact]
    public void Partials_of_this_install_are_deleted_and_another_installs_are_kept()
    {
        string[] names =
        [
            Name(Id, 1) + ".partial", Name(Other, 1) + ".partial", Name(Id, 2), "notes.db.partial",
            Name(Id, 3) + ".partial.partial", Name(Id, 4) + ".partial-journal", Name(Other, 4) + ".partial-journal",
            Name(Id, 5) + ".partial-wal",
        ];

        Assert.Equal([Name(Id, 1) + ".partial", Name(Id, 4) + ".partial-journal"], Backups.PartialsToDelete(names, Id));
    }

    internal static string Connection(string path, bool readOnly = false) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Pooling = false,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
    }.ToString();

    internal static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static long Count(string path)
    {
        using var connection = new SqliteConnection(Connection(path, readOnly: true));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM rows";
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public void A_copy_taken_while_another_connection_holds_a_write_has_the_committed_rows()
    {
        using var folder = new TestFolder();
        var source = folder.File("budget.db");
        using var writer = new SqliteConnection(Connection(source));
        writer.Open();
        Run(writer, "PRAGMA journal_mode=WAL; CREATE TABLE rows (n INTEGER); INSERT INTO rows VALUES (1), (2), (3);");
        Run(writer, "BEGIN IMMEDIATE; INSERT INTO rows VALUES (4);");

        var destination = Path.Combine(folder.Path, Backups.FileName(Id, new DateTime(2026, 12, 18, 9, 30, 15)));
        Backups.Copy(source, destination);

        Assert.Equal(3, Count(destination));
        Assert.False(File.Exists(destination + ".partial"));
        Run(writer, "ROLLBACK;");
    }

    [Fact]
    public void A_copy_over_a_leftover_partial_and_its_journal_leaves_neither()
    {
        using var folder = new TestFolder();
        var source = folder.File("budget.db");
        using (var setup = new SqliteConnection(Connection(source)))
        {
            setup.Open();
            Run(setup, "CREATE TABLE rows (n INTEGER); INSERT INTO rows VALUES (1), (2);");
        }
        var destination = folder.File(Backups.FileName(Id, new DateTime(2026, 12, 18, 9, 30, 15)));
        File.WriteAllText(destination + ".partial", "a copy cut short");
        File.WriteAllText(destination + ".partial-journal", "its journal");

        Backups.Copy(source, destination);

        Assert.Equal(2, Count(destination));
        Assert.False(File.Exists(destination + ".partial"));
        Assert.False(File.Exists(destination + ".partial-journal"));
        Assert.Equal(new[] { destination, source }.Order(StringComparer.Ordinal),
            Directory.GetFiles(folder.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_missing_database_is_never_created_by_a_copy()
    {
        using var folder = new TestFolder();
        var source = folder.File("budget.db");

        Assert.ThrowsAny<SqliteException>(() => Backups.Copy(source, folder.File("copy.db")));
        Assert.False(File.Exists(source));
        Assert.False(File.Exists(folder.File("copy.db")));
    }
}

public class BackupFailureNoticeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(10));

    [Fact]
    public void The_first_failure_is_announced()
    {
        Assert.True(Backups.AnnouncesFailure(asked: false, lastNotice: null, Now));
    }

    [Fact]
    public void A_daily_copy_that_fails_again_within_a_day_is_not_announced_again()
    {
        Assert.False(Backups.AnnouncesFailure(asked: false, lastNotice: Now.AddHours(-1), Now));
        Assert.True(Backups.AnnouncesFailure(asked: false, lastNotice: Now.AddHours(-24), Now));
    }

    [Fact]
    public void A_copy_into_a_folder_just_chosen_that_fails_is_announced_at_once()
    {
        // The person has just acted, so they hear about it now, even an hour after the last notice.
        Assert.True(Backups.AnnouncesFailure(asked: true, lastNotice: Now.AddHours(-1), Now));
    }

    [Fact]
    public void A_notice_dated_after_now_does_not_silence_the_next_failure()
    {
        Assert.True(Backups.AnnouncesFailure(asked: false, lastNotice: Now.AddHours(1), Now));
    }
}

public class BackupCopiesNowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(10));

    [Fact]
    public void A_copy_asked_for_is_taken_however_recent_the_last()
    {
        Assert.True(Backups.CopiesNow(asked: true, last: Now.AddMinutes(-5), Now));
    }

    [Fact]
    public void A_daily_copy_is_taken_only_when_due()
    {
        Assert.False(Backups.CopiesNow(asked: false, last: Now.AddMinutes(-5), Now));
        Assert.True(Backups.CopiesNow(asked: false, last: Now.AddHours(-25), Now));
    }
}
