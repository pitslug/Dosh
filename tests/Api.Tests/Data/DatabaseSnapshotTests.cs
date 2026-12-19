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

    [Fact]
    public void A_note_names_its_source_database_and_reads_back_exactly()
    {
        foreach (var source in new[] { "dosh", "my;budget=2026", "Budget " + Backslash + " é😀", new string('c', 63) })
        {
            var note = new SnapshotNote(SnapshotState.Pending, 3, "M3", "0.9.1", source);
            Assert.True(DatabaseSnapshot.IsNoteWritable(note), source);
            Assert.Equal(note, DatabaseSnapshot.ReadNote(DatabaseSnapshot.NoteText(note)));
        }
    }

    [Fact]
    public void Two_long_databases_sharing_their_first_43_bytes_never_see_each_others_copies()
    {
        var mine = new string('d', 43) + "_production";
        var theirs = new string('d', 43) + "_staging";
        var myCopy = DatabaseSnapshot.NameFor(mine, Noon);
        var theirCopy = DatabaseSnapshot.NameFor(theirs, Noon.AddSeconds(1));
        var databases = new (string Name, string? Comment)[]
        {
            (myCopy, DatabaseSnapshot.NoteText(new SnapshotNote(SnapshotState.Good, 4, "M4", "0.9.1", mine))),
            (theirCopy, DatabaseSnapshot.NoteText(new SnapshotNote(SnapshotState.Pending, 4, "M4", "0.9.1", theirs))),
        };

        var copies = DatabaseSnapshot.CopiesOf(mine, databases);

        var only = Assert.Single(copies);
        Assert.Equal(myCopy, only.Name);
        Assert.Null(DatabaseSnapshot.ToReuse(copies, Noon));
        Assert.Empty(DatabaseSnapshot.Settle(copies, taken: null).Drop);
    }

    [Fact]
    public void A_copy_of_a_long_database_whose_note_names_no_source_is_unknown_never_reused_or_dropped()
    {
        var database = new string('e', 50);
        var databases = new (string Name, string? Comment)[]
        {
            (DatabaseSnapshot.NameFor(database, Noon), DatabaseSnapshot.NoteText(Note(SnapshotState.Pending, 1))),
            (DatabaseSnapshot.NameFor(database, Noon.AddSeconds(1)), DatabaseSnapshot.NoteText(Note(SnapshotState.Good, 1))),
            (DatabaseSnapshot.NameFor(database, Noon.AddSeconds(2)), DatabaseSnapshot.NoteText(Note(SnapshotState.Good, 2))),
            (DatabaseSnapshot.NameFor(database, Noon.AddSeconds(3)), DatabaseSnapshot.NoteText(Note(SnapshotState.Good, 3))),
        };

        var copies = DatabaseSnapshot.CopiesOf(database, databases);

        Assert.Equal(4, copies.Count);
        Assert.All(copies, c => Assert.Equal(SnapshotState.Unknown, c.State));
        Assert.Null(DatabaseSnapshot.ToReuse(copies, Noon));
        var plan = DatabaseSnapshot.Settle(copies, taken: null);
        Assert.Empty(plan.Drop);
        Assert.Equal(4, plan.Unknown);
    }

    [Fact]
    public void A_copy_of_a_short_database_whose_note_names_no_source_is_still_read()
    {
        var copy = Assert.Single(DatabaseSnapshot.NotedCopiesOf("dosh", [Copy("20261206010203", Note(SnapshotState.Good, 5))]));
        Assert.Equal(Note(SnapshotState.Good, 5), copy.Note);
        Assert.Equal(new SnapshotCopy("dosh_snap_20261206010203", Noon, 5, "M5", SnapshotState.Good), copy.Copy);
    }

    private static readonly string Backslash = ((char)92).ToString();
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static SnapshotNote Note(SnapshotState state, int applied, string version = "0.3.0") => new(state, applied, "M" + applied, version);

    private static (string Name, string? Comment) Copy(string stamp, SnapshotNote? note) =>
        ("dosh_snap_" + stamp, note is null ? null : DatabaseSnapshot.NoteText(note));

    private static IReadOnlyList<SnapshotCopy> CopiesIn(params (string Name, string? Comment)[] databases) =>
        DatabaseSnapshot.CopiesOf("dosh", databases);

    [Fact]
    public void A_note_is_written_as_state_applied_last_and_version()
    {
        Assert.Equal("state=pending;applied=40;last=M40;version=0.3.0", DatabaseSnapshot.NoteText(Note(SnapshotState.Pending, 40)));
        Assert.Equal("state=good;applied=41;last=M41;version=0.0.0-dev", DatabaseSnapshot.NoteText(Note(SnapshotState.Good, 41, "0.0.0-dev")));
    }

    [Fact]
    public void A_note_reads_back_as_written()
    {
        var note = new SnapshotNote(SnapshotState.Good, 42, "20261205010203_LoanScheduleHeldOnce", "0.3.1-dev.5+84f0219");

        Assert.Equal(note, DatabaseSnapshot.ReadNote(DatabaseSnapshot.NoteText(note)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("taken by hand before the upgrade")]
    [InlineData("state=later;applied=1;last=M1;version=0.3.0")]
    [InlineData("state=pending;applied=x;last=M1;version=0.3.0")]
    [InlineData("state=pending;applied=-1;last=M1;version=0.3.0")]
    [InlineData("state=pending;applied=1;last=;version=0.3.0")]
    [InlineData("state=pending;applied=1;last=M1")]
    [InlineData("state=pending;applied=1;last=M1;version=0.3.0;extra=1")]
    [InlineData("applied=1;state=pending;last=M1;version=0.3.0")]
    [InlineData("snapshot before migrating; version=0.3.0; applied=1; last=M1")]
    public void A_missing_or_unreadable_note_is_unknown(string? comment) => Assert.Null(DatabaseSnapshot.ReadNote(comment));

    [Fact]
    public void A_note_holding_a_backslash_or_a_separator_cannot_be_written()
    {
        Assert.True(DatabaseSnapshot.IsNoteWritable(Note(SnapshotState.Pending, 1, "0.3.1-dev.5+84f0219")));
        foreach (var bad in new[] { "0.3" + Backslash + "0", "0.3;0", "0.3=0", "", "0.3" + (char)0 })
        {
            Assert.False(DatabaseSnapshot.IsNoteWritable(Note(SnapshotState.Pending, 1, bad)), bad);
            Assert.False(DatabaseSnapshot.IsNoteWritable(new SnapshotNote(SnapshotState.Pending, 1, bad, "0.3.0")), bad);
        }
    }

    [Fact]
    public void A_comment_literal_doubles_single_quotes() =>
        Assert.Equal("'it''s'", DatabaseSnapshot.Literal("it's"));

    [Fact]
    public void An_upgrade_with_no_pending_copy_takes_a_new_one()
    {
        var copies = CopiesIn(Copy("20261101000000", Note(SnapshotState.Good, 38)), ("dosh", null));

        Assert.Null(DatabaseSnapshot.ToReuse(copies, Now));
    }

    [Fact]
    public void A_pending_copy_is_reused_and_no_new_copy_is_taken_the_fewest_applied_first_then_the_oldest()
    {
        var copies = CopiesIn(
            Copy("20261206030000", Note(SnapshotState.Pending, 41)), Copy("20261206020000", Note(SnapshotState.Pending, 40)),
            Copy("20261206010000", Note(SnapshotState.Pending, 40)), Copy("20261101000000", Note(SnapshotState.Good, 30)));

        Assert.Equal("dosh_snap_20261206010000", DatabaseSnapshot.ToReuse(copies, Now));
    }

    [Theory]
    [InlineData("0.3.0", "0.3.1", "0.3.2")]
    [InlineData("0.0.0-dev", "0.0.0-dev", "0.0.0-dev")]
    public void Two_failed_starts_then_a_success_leave_exactly_the_copy_from_before_the_upgrade_now_good(string first, string second, string third)
    {
        // Before the upgrade: two good copies from earlier updates. 40 migrations applied. Their notes name the versions of
        // the later starts (in the first row; the same version everywhere in the second), so a rule that read the version
        // would keep the wrong copy: the one dropped names the version that finally succeeds.
        var databases = new List<(string Name, string? Comment)>
        {
            ("dosh", null), ("postgres", null),
            Copy("20261001000000", Note(SnapshotState.Good, 36, third)), Copy("20261101000000", Note(SnapshotState.Good, 38, second)),
        };

        // First start: nothing pending, so it takes a copy of 40 and notes it pending; its migration fails part-way.
        Assert.Null(DatabaseSnapshot.ToReuse(DatabaseSnapshot.CopiesOf("dosh", databases), Now));
        databases.Add(Copy("20261206010000", Note(SnapshotState.Pending, 40, first)));

        // Second start, a new image: the pending copy is reused; nothing new is taken; it fails again.
        Assert.Equal("dosh_snap_20261206010000", DatabaseSnapshot.ToReuse(DatabaseSnapshot.CopiesOf("dosh", databases), Now));

        // Third start succeeds: the pending copy becomes good and the two good copies with the most applied stay.
        Assert.Equal("dosh_snap_20261206010000", DatabaseSnapshot.ToReuse(DatabaseSnapshot.CopiesOf("dosh", databases), Now));
        var plan = DatabaseSnapshot.Settle(DatabaseSnapshot.CopiesOf("dosh", databases), "dosh_snap_20261206010000");

        Assert.Equal(["dosh_snap_20261206010000"], plan.MarkGood);
        Assert.Equal(["dosh_snap_20261001000000"], plan.Drop);
        Assert.Equal(0, plan.Unknown);
        // The copy kept is the one the first image took; reusing it rewrote nothing.
        Assert.Equal(first, DatabaseSnapshot.NotedCopiesOf("dosh", databases).Single(c => c.Copy.Name == "dosh_snap_20261206010000").Note?.Version);
    }

    [Fact]
    public void A_pending_copy_from_within_a_day_is_reused_and_an_older_one_is_left_and_never_reused()
    {
        var recent = CopiesIn(Copy("20261205130000", Note(SnapshotState.Pending, 40)));  // 23 hours before Now
        var stale = CopiesIn(Copy("20261205110000", Note(SnapshotState.Pending, 40)));   // 25 hours before Now

        Assert.Equal("dosh_snap_20261205130000", DatabaseSnapshot.ToReuse(recent, Now));
        Assert.Empty(DatabaseSnapshot.StalePending(recent, Now));
        Assert.Null(DatabaseSnapshot.ToReuse(stale, Now));
        Assert.Equal(["dosh_snap_20261205110000"], DatabaseSnapshot.StalePending(stale, Now));
    }

    [Fact]
    public void Settling_keeps_every_copy_it_marks_good_and_the_copy_this_start_took_before_filling_to_two()
    {
        // This start took a copy at 5 applied (a database restored from an old backup) beside good copies with more.
        var plan = DatabaseSnapshot.Settle(CopiesIn(
            Copy("20261206010000", Note(SnapshotState.Pending, 5)), Copy("20261101000000", Note(SnapshotState.Good, 40)),
            Copy("20261102000000", Note(SnapshotState.Good, 41))), "dosh_snap_20261206010000");

        Assert.Equal(["dosh_snap_20261206010000"], plan.MarkGood);
        Assert.Equal(["dosh_snap_20261101000000"], plan.Drop);

        // The copy this start reused is kept even when already good.
        var reused = DatabaseSnapshot.Settle(CopiesIn(
            Copy("20261206010000", Note(SnapshotState.Good, 5)), Copy("20261101000000", Note(SnapshotState.Good, 40)),
            Copy("20261102000000", Note(SnapshotState.Good, 41))), "dosh_snap_20261206010000");
        Assert.Equal(["dosh_snap_20261101000000"], reused.Drop);

        // A pending copy this start did not take (a start with nothing pending) is marked good and kept all the same.
        var marked = DatabaseSnapshot.Settle(CopiesIn(
            Copy("20261206010000", Note(SnapshotState.Pending, 5)), Copy("20261101000000", Note(SnapshotState.Good, 40)),
            Copy("20261102000000", Note(SnapshotState.Good, 41))), null);
        Assert.Equal(["dosh_snap_20261206010000"], marked.MarkGood);
        Assert.Equal(["dosh_snap_20261101000000"], marked.Drop);
    }

    [Fact]
    public void A_note_holding_a_backslash_reads_as_unknown() =>
        Assert.Null(DatabaseSnapshot.ReadNote("state=good;applied=1;last=M" + Backslash + "1;version=0.3.0"));

    [Fact]
    public void A_start_with_nothing_pending_turns_every_pending_copy_good()
    {
        var plan = DatabaseSnapshot.Settle(taken: null, copies: CopiesIn(
            Copy("20261206010000", Note(SnapshotState.Pending, 40)), Copy("20261206020000", Note(SnapshotState.Pending, 41))));

        Assert.Equal(["dosh_snap_20261206020000", "dosh_snap_20261206010000"], plan.MarkGood);
        Assert.Empty(plan.Drop);
    }

    [Fact]
    public void Settling_keeps_the_two_good_copies_with_the_most_applied_and_a_tie_keeps_the_newer()
    {
        var plan = DatabaseSnapshot.Settle(taken: null, copies: CopiesIn(
            Copy("20260101000000", Note(SnapshotState.Good, 40)), Copy("20260201000000", Note(SnapshotState.Good, 41)),
            Copy("20260301000000", Note(SnapshotState.Good, 41)), Copy("20260401000000", Note(SnapshotState.Good, 39))));

        Assert.Empty(plan.MarkGood);
        Assert.Equal(["dosh_snap_20260401000000", "dosh_snap_20260101000000"], plan.Drop);
    }

    [Fact]
    public void A_clock_behind_older_copies_does_not_cost_the_newest_copy_its_place()
    {
        var plan = DatabaseSnapshot.Settle(taken: null, copies: CopiesIn(
            Copy("20260101000000", Note(SnapshotState.Good, 30)), Copy("20250101000000", Note(SnapshotState.Good, 31)),
            Copy("20200101000000", Note(SnapshotState.Pending, 32))));

        Assert.Equal(["dosh_snap_20200101000000"], plan.MarkGood);
        Assert.Equal(["dosh_snap_20260101000000"], plan.Drop);
    }

    [Fact]
    public void A_copy_with_an_unknown_note_is_never_dropped_or_reused_and_is_counted()
    {
        var copies = CopiesIn(
            Copy("20200101000000", null), ("dosh_snap_20210101000000", "state=pending;applied=x;last=M1;version=0.3.0"),
            Copy("20250101000000", Note(SnapshotState.Good, 10)), Copy("20250201000000", Note(SnapshotState.Good, 11)),
            Copy("20250301000000", Note(SnapshotState.Good, 12)));

        Assert.Null(DatabaseSnapshot.ToReuse(copies, Now));
        var plan = DatabaseSnapshot.Settle(copies, null);
        Assert.Equal(["dosh_snap_20250101000000"], plan.Drop);
        Assert.Equal(2, plan.Unknown);
    }

    [Fact]
    public void The_database_itself_and_the_maintenance_database_are_never_copies()
    {
        // A 63-byte name that is itself shaped like a copy of its own first 43 bytes.
        var prefix = new string('a', 43);
        var source = prefix + "_snap_20200101000000";
        var good = DatabaseSnapshot.NoteText(new SnapshotNote(SnapshotState.Good, 1, "M1", "0.3.0", source));
        (string, string?)[] databases =
        [
            (source, good), (prefix + "_snap_20190101000000", good), (prefix + "_snap_20180101000000", good),
            (prefix + "_snap_20170101000000", good), ("postgres", good),
        ];

        var copies = DatabaseSnapshot.CopiesOf(source, databases);

        Assert.DoesNotContain(copies, c => c.Name == source || c.Name == "postgres");
        Assert.Equal([prefix + "_snap_20170101000000"], DatabaseSnapshot.Settle(copies, null).Drop);
    }
}
