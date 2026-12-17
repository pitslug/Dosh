namespace Budgeting.Tray.Rules.Tests;

public class DesktopSettingsTests
{
    private static readonly DesktopSettings Missing = new(null, null, null, null, false, false);

    private static DesktopSettings ReadText(TestFolder folder, string json)
    {
        var path = folder.File("desktop.json");
        File.WriteAllText(path, json);
        return DesktopSettingsFile.Read(path);
    }

    [Fact]
    public void What_is_written_reads_back()
    {
        using var folder = new TestFolder();
        var path = folder.File("desktop.json");
        var value = new DesktopSettings(47815, folder.Path, "0123abcd",
            new DateTimeOffset(2026, 12, 18, 9, 30, 15, TimeSpan.FromHours(10)), true, true);

        DesktopSettingsFile.Write(path, value);

        Assert.Equal(value, DesktopSettingsFile.Read(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_missing_file_reads_as_every_field_missing()
    {
        using var folder = new TestFolder();
        Assert.Equal(Missing, DesktopSettingsFile.Read(folder.File("desktop.json")));
    }

    [Theory]
    [InlineData(1023, null)]
    [InlineData(1024, 1024)]
    [InlineData(65535, 65535)]
    [InlineData(65536, null)]
    [InlineData(0, null)]
    [InlineData(-47815, null)]
    public void A_port_outside_1024_to_65535_reads_as_missing(int stored, int? read)
    {
        using var folder = new TestFolder();
        var settings = ReadText(folder, "{\"port\": " + stored + ", \"firstStartDone\": true}");
        Assert.Equal(read, settings.Port);
        Assert.True(settings.FirstStartDone);
    }

    [Fact]
    public void A_port_that_is_not_a_whole_number_reads_as_missing()
    {
        using var folder = new TestFolder();
        Assert.Null(ReadText(folder, """{"port": "47815"}""").Port);
        Assert.Null(ReadText(folder, """{"port": 47815.5}""").Port);
        Assert.Null(ReadText(folder, """{"port": 4781500000000}""").Port);
    }

    [Fact]
    public void A_backup_folder_that_is_not_a_full_path_reads_as_missing()
    {
        using var folder = new TestFolder();
        var full = new DesktopSettings(null, folder.Path, null, null, false, false);
        DesktopSettingsFile.Write(folder.File("desktop.json"), full);
        Assert.Equal(folder.Path, DesktopSettingsFile.Read(folder.File("desktop.json")).BackupFolder);

        Assert.Null(ReadText(folder, """{"backupFolder": "backups"}""").BackupFolder);
        Assert.Null(ReadText(folder, """{"backupFolder": ""}""").BackupFolder);
        Assert.Null(ReadText(folder, """{"backupFolder": 5}""").BackupFolder);
    }

    [Theory]
    [InlineData("0123abcd", "0123abcd")]
    [InlineData("0123ABCD", null)]
    [InlineData("0123abc", null)]
    [InlineData("0123abcde", null)]
    [InlineData("0123abcg", null)]
    [InlineData("", null)]
    public void An_install_id_is_exactly_eight_lowercase_hex_characters(string stored, string? read)
    {
        using var folder = new TestFolder();
        Assert.Equal(read, ReadText(folder, "{\"installId\": \"" + stored + "\"}").InstallId);
    }

    [Fact]
    public void An_install_id_followed_by_a_line_break_reads_as_missing()
    {
        using var folder = new TestFolder();
        Assert.Null(ReadText(folder, """{"installId": "0123abcd\n"}""").InstallId);
    }

    [Fact]
    public void A_lone_surrogate_reads_as_that_field_missing()
    {
        using var folder = new TestFolder();
        var settings = ReadText(folder, """{"port": 47815, "backupFolder": "\ud800", "installId": "\udc00"}""");
        Assert.Equal(new DesktopSettings(47815, null, null, null, false, false), settings);
    }

    [Fact]
    public void A_field_of_the_wrong_kind_reads_as_missing_and_the_others_stay()
    {
        using var folder = new TestFolder();
        var settings = ReadText(folder,
            """{"port": 47816, "lastBackupAt": "yesterday", "lastBackupFailed": "yes", "firstStartDone": 1, "installId": "0123abcd"}""");
        Assert.Equal(new DesktopSettings(47816, null, "0123abcd", null, false, false), settings);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[1, 2]")]
    [InlineData("""{"port": 47815""")]
    [InlineData("null")]
    public void A_file_that_does_not_parse_as_an_object_reads_as_missing(string text)
    {
        using var folder = new TestFolder();
        Assert.Equal(Missing, ReadText(folder, text));
    }

    [Fact]
    public void A_write_killed_before_its_move_leaves_the_old_file_to_read()
    {
        using var folder = new TestFolder();
        var path = folder.File("desktop.json");
        var old = new DesktopSettings(47815, null, "0123abcd", null, false, true);
        DesktopSettingsFile.Write(path, old);

        // A write that died after it began the temporary file and before the move.
        File.WriteAllText(path + ".tmp", "{\"port\": 478");

        Assert.Equal(old, DesktopSettingsFile.Read(path));

        var next = old with { Port = 47816 };
        DesktopSettingsFile.Write(path, next);
        Assert.Equal(next, DesktopSettingsFile.Read(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_file_starting_with_a_byte_order_mark_reads_every_field()
    {
        using var folder = new TestFolder();
        var path = folder.File("desktop.json");
        var value = new DesktopSettings(47815, folder.Path, "0123abcd",
            new DateTimeOffset(2026, 12, 18, 9, 30, 15, TimeSpan.Zero), true, true);
        DesktopSettingsFile.Write(path, value);
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. File.ReadAllBytes(path)]);

        Assert.Equal(value, DesktopSettingsFile.Read(path));
    }

    [Fact]
    public async Task Two_updates_at_once_changing_different_fields_both_land()
    {
        using var folder = new TestFolder();
        var path = folder.File("desktop.json");
        DesktopSettingsFile.Write(path, DesktopSettings.Empty);

        for (var round = 0; round < 10; round++)
        {
            var port = 47815 + round % 21;
            var at = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero).AddMinutes(round);
            using var bothReading = new Barrier(2);
            var a = Task.Run(() => DesktopSettingsFile.Update(path, s =>
            {
                bothReading.SignalAndWait(TimeSpan.FromMilliseconds(100));
                return s with { Port = port };
            }));
            var b = Task.Run(() => DesktopSettingsFile.Update(path, s =>
            {
                bothReading.SignalAndWait(TimeSpan.FromMilliseconds(100));
                return s with { LastBackupAt = at };
            }));
            await Task.WhenAll(a, b);

            var read = DesktopSettingsFile.Read(path);
            Assert.Equal(port, read.Port);
            Assert.Equal(at, read.LastBackupAt);
        }
    }

    [Fact]
    public void An_update_returns_what_it_wrote()
    {
        using var folder = new TestFolder();
        var path = folder.File("desktop.json");

        var written = DesktopSettingsFile.Update(path, s => s with { FirstStartDone = true });

        Assert.Equal(DesktopSettings.Empty with { FirstStartDone = true }, written);
        Assert.Equal(written, DesktopSettingsFile.Read(path));
    }

    [Fact]
    public void A_new_install_id_has_the_shape_the_file_keeps()
    {
        var ids = Enumerable.Range(0, 20).Select(_ => DesktopSettingsFile.NewInstallId()).ToList();
        using var folder = new TestFolder();
        foreach (var id in ids)
            Assert.Equal(id, ReadText(folder, "{\"installId\": \"" + id + "\"}").InstallId);
        Assert.True(ids.Distinct().Count() > 1);
    }
}
