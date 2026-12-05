using System.Text;
using Budgeting.Api.Data;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// The rules of the snapshot taken before a migration (docs/SPEC.md 6.2) that need no database: the setting, the name, which
/// snapshots a prune keeps, and what a failed migration does with the snapshot it took. The Postgres behaviour is in
/// <see cref="DatabaseSnapshotPostgresTests"/>.
/// </summary>
public class DatabaseSnapshotTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 1, 2, 3, TimeSpan.Zero);
    private static readonly string Quote = '"'.ToString();
    private static readonly string Nul = ((char)0).ToString();

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("on", true)]
    [InlineData(" ON ", true)]
    [InlineData("off", false)]
    [InlineData("Off", false)]
    public void The_setting_is_on_by_default_and_reads_on_or_off_in_any_case(string? value, bool expected) =>
        Assert.Equal(expected, DatabaseSnapshot.ParseSetting(value));

    [Theory]
    [InlineData("yes")]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("o n")]
    public void Any_other_setting_value_is_refused(string value) => Assert.Null(DatabaseSnapshot.ParseSetting(value));

    [Theory]
    [InlineData(0, 5, false)]
    [InlineData(3, 0, false)]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, true)]
    public void A_snapshot_is_taken_only_with_migrations_pending_on_a_database_that_already_has_some_applied(int pending, int applied, bool expected) =>
        Assert.Equal(expected, DatabaseSnapshot.ShouldTake(pending, applied));

    [Fact]
    public void The_name_is_the_database_then_snap_then_the_utc_time_to_the_second() =>
        Assert.Equal("dosh_snap_20261206010203", DatabaseSnapshot.NameFor("dosh", Noon));

    [Fact]
    public void The_name_uses_utc_whatever_offset_the_clock_gives() =>
        Assert.Equal("dosh_snap_20261205230203", DatabaseSnapshot.NameFor("dosh", new DateTimeOffset(2026, 12, 6, 9, 2, 3, TimeSpan.FromHours(10))));

    [Fact]
    public void A_long_database_name_is_shortened_so_the_whole_name_fits_63_bytes()
    {
        var database = new string('a', 63);

        var name = DatabaseSnapshot.NameFor(database, Noon);

        Assert.Equal(63, Encoding.UTF8.GetByteCount(name));
        Assert.Equal(new string('a', 43) + "_snap_20261206010203", name);
    }

    [Theory]
    [InlineData("é")]
    [InlineData("😀")]
    public void Shortening_counts_bytes_and_never_cuts_a_character_in_half(string unit)
    {
        var database = string.Concat(Enumerable.Repeat(unit, 40));

        var name = DatabaseSnapshot.NameFor(database, Noon);

        Assert.True(Encoding.UTF8.GetByteCount(name) <= 63, name);
        var prefix = name[..^"_snap_20261206010203".Length];
        Assert.True(prefix.Length > 0);
        Assert.Equal(prefix, string.Concat(Enumerable.Repeat(unit, prefix.Length / unit.Length)));
        Assert.Equal(name, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)));
    }

    [Theory]
    [InlineData("dosh")]
    [InlineData("my-budget")]
    [InlineData("Budget 2026")]
    [InlineData("dosh_snap_20200101000000")]
    public void A_name_that_quoting_handles_is_usable(string database) => Assert.True(DatabaseSnapshot.IsNameUsable(database));

    [Fact]
    public void A_name_with_a_double_quote_or_a_nul_is_not_usable()
    {
        Assert.False(DatabaseSnapshot.IsNameUsable("do" + Quote + "sh"));
        Assert.False(DatabaseSnapshot.IsNameUsable("do" + Nul + "sh"));
        Assert.False(DatabaseSnapshot.IsNameUsable(""));
    }

    [Fact]
    public void An_identifier_is_always_quoted_with_double_quotes_doubled()
    {
        Assert.Equal(Quote + "my-budget" + Quote, DatabaseSnapshot.Quote("my-budget"));
        Assert.Equal(Quote + "a" + Quote + Quote + "b" + Quote, DatabaseSnapshot.Quote("a" + Quote + "b"));
    }

    [Theory]
    [InlineData("dosh_snap_20261206010203", true)]
    [InlineData("dosh_snap_20200101000000", true)]
    [InlineData("doshXsnapX20261206010203", false)] // what a LIKE pattern's _ would match
    [InlineData("dosh_snap_2026120601020", false)]
    [InlineData("dosh_snap_202612060102031", false)]
    [InlineData("dosh_snap_2026120601020a", false)]
    [InlineData("dosh_snap_٢٠٢٦١٢٠٦٠١٠٢٠٣", false)] // digits, but not ASCII
    [InlineData("dosh2_snap_20261206010203", false)]
    [InlineData("dos_snap_20261206010203", false)]
    [InlineData("dosh", false)]
    [InlineData("dosh_snap_20261206010203_snap_20261206010203", false)]
    public void Only_the_database_prefix_snap_and_exactly_14_ascii_digits_is_a_snapshot_of_it(string candidate, bool expected) =>
        Assert.Equal(expected, DatabaseSnapshot.IsSnapshotOf("dosh", candidate));

    [Fact]
    public void A_snapshot_of_a_long_database_is_recognised_by_its_shortened_prefix()
    {
        var database = new string('b', 60);
        var name = DatabaseSnapshot.NameFor(database, Noon);

        Assert.True(DatabaseSnapshot.IsSnapshotOf(database, name));
        Assert.False(DatabaseSnapshot.IsSnapshotOf(database, database + "_snap_20261206010203"));
    }

    private const string Running = "0.3.0";
    private const string Earlier = "0.2.0";

    private static (string Name, string? Comment) Snap(string stamp, string? version, int applied = 0) =>
        ("dosh_snap_" + stamp, version is null ? null : DatabaseSnapshot.NoteText(new SnapshotNote(version, applied, "M" + applied)));

    [Fact]
    public void A_note_reads_back_as_written()
    {
        var note = new SnapshotNote("0.3.1-dev.5+84f0219", 42, "20261205010203_LoanScheduleHeldOnce");

        Assert.Equal(note, DatabaseSnapshot.ReadNote(DatabaseSnapshot.NoteText(note)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("taken by hand before the upgrade")]
    [InlineData("snapshot before migrating; version=0.3.0; applied=x; last=M1")]
    [InlineData("snapshot before migrating; version=0.3.0; applied=-1; last=M1")]
    [InlineData("snapshot before migrating; version=; applied=1; last=M1")]
    [InlineData("snapshot before migrating; version=0.3.0; applied=1")]
    [InlineData("snapshot before migrating; version=0.3.0; applied=1; last=M1; extra=1")]
    [InlineData("something else; version=0.3.0; applied=1; last=M1")]
    public void A_missing_or_unreadable_note_is_unknown(string? comment) => Assert.Null(DatabaseSnapshot.ReadNote(comment));

    [Fact]
    public void A_comment_literal_doubles_single_quotes() =>
        Assert.Equal("'it''s'", DatabaseSnapshot.Literal("it's"));

    [Fact]
    public void After_two_partial_failures_and_a_success_the_copy_from_before_the_upgrade_is_kept()
    {
        // 40 applied before the upgrade; the first two starts each committed one migration and failed; the third succeeded.
        (string, string?)[] existing =
        [
            Snap("20261101000000", Earlier, 38), Snap("20261115000000", Earlier, 39),
            Snap("20261206010000", Running, 40), Snap("20261206020000", Running, 41), Snap("20261206030000", Running, 42),
            ("dosh", null), ("postgres", null),
        ];

        var dropped = DatabaseSnapshot.ToPrune("dosh", "dosh_snap_20261206030000", Running, existing);

        // Kept: this start's own (42), the running version's fewest (40, the database as the old image left it), the newest other (41).
        Assert.Equal(["dosh_snap_20261115000000", "dosh_snap_20261101000000"], dropped);
    }

    [Fact]
    public void The_snapshot_this_start_took_is_kept_by_name_even_with_a_clock_behind_the_others()
    {
        (string, string?)[] existing =
        [
            Snap("20250101000000", Earlier, 30), Snap("20260101000000", Earlier, 31), Snap("20200101000000", Running, 32),
        ];

        var dropped = DatabaseSnapshot.ToPrune("dosh", "dosh_snap_20200101000000", Running, existing);

        Assert.Equal(["dosh_snap_20250101000000"], dropped);
    }

    [Fact]
    public void Among_the_running_versions_snapshots_the_fewest_migrations_wins_and_a_tie_keeps_the_oldest()
    {
        (string, string?)[] existing =
        [
            Snap("20261206010000", Running, 41), Snap("20261206020000", Running, 40), Snap("20261206030000", Running, 40),
            Snap("20261206040000", Running, 43), Snap("20261206050000", Running, 44),
        ];

        var dropped = DatabaseSnapshot.ToPrune("dosh", "dosh_snap_20261206050000", Running, existing);

        Assert.Equal(["dosh_snap_20261206030000", "dosh_snap_20261206010000"], dropped);
    }

    [Fact]
    public void A_snapshot_with_an_unknown_note_is_only_ever_kept_as_the_newest_other()
    {
        (string, string?)[] existing =
        [
            ("dosh_snap_20200101000000", "snapshot before migrating; version=0.3.0; applied=x; last=M1"),
            Snap("20210101000000", null), Snap("20220101000000", Earlier, 10), Snap("20261206010000", Running, 12),
        ];

        var dropped = DatabaseSnapshot.ToPrune("dosh", "dosh_snap_20261206010000", Running, existing);

        Assert.Equal(["dosh_snap_20210101000000", "dosh_snap_20200101000000"], dropped);

        (string, string?)[] newestUnknown = [.. existing, Snap("20230101000000", null)];
        Assert.Equal(["dosh_snap_20220101000000", "dosh_snap_20210101000000", "dosh_snap_20200101000000"],
            DatabaseSnapshot.ToPrune("dosh", "dosh_snap_20261206010000", Running, newestUnknown));
    }

    [Fact]
    public void A_prune_never_drops_the_database_itself_or_the_maintenance_database()
    {
        // A 63-byte name that is itself shaped like a snapshot of its own first 43 bytes.
        var prefix = new string('a', 43);
        var source = prefix + "_snap_20200101000000";
        (string, string?)[] existing =
        [
            (source, null), (prefix + "_snap_20190101000000", null), (prefix + "_snap_20180101000000", null),
            (prefix + "_snap_20261206010000", null), ("postgres", null),
        ];

        var dropped = DatabaseSnapshot.ToPrune(source, prefix + "_snap_20261206010000", Running, existing);

        Assert.DoesNotContain(source, dropped);
        Assert.DoesNotContain("postgres", dropped);
        Assert.Equal([prefix + "_snap_20180101000000"], dropped);
    }

    [Fact]
    public void A_prune_with_nothing_beyond_three_drops_nothing()
    {
        (string, string?)[] existing =
            [Snap("20240101000000", Earlier, 1), Snap("20250101000000", Running, 1), Snap("20261206010000", Running, 2), ("dosh", null)];

        Assert.Empty(DatabaseSnapshot.ToPrune("dosh", "dosh_snap_20261206010000", Running, existing));
    }

    [Fact]
    public void A_failed_migration_that_committed_nothing_drops_its_snapshot()
    {
        Assert.False(DatabaseSnapshot.KeepAfterFailedMigrate(["A", "B"], ["A", "B"]));
    }

    [Fact]
    public void A_failed_migration_that_committed_some_keeps_its_snapshot()
    {
        Assert.True(DatabaseSnapshot.KeepAfterFailedMigrate(["A", "B"], ["A", "B", "C"]));
    }

    [Fact]
    public void A_failed_migration_whose_applied_list_cannot_be_read_keeps_its_snapshot()
    {
        Assert.True(DatabaseSnapshot.KeepAfterFailedMigrate(["A", "B"], null));
    }
}
