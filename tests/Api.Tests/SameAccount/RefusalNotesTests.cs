using Budgeting.Api.SameAccount;
using Budgeting.Api.Tests.Logging;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.SameAccount;

/// <summary>A refused connection is one warning, never a flood of them (docs/SPEC.md 4.34 "This Windows account only").</summary>
public class RefusalNotesTests
{
    private sealed class Clock : TimeProvider
    {
        public long Ticks { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    [Fact]
    public void The_first_refusal_is_written_at_once_and_the_rest_are_counted_into_the_next_line()
    {
        var logs = new RecordingLogs();
        var clock = new Clock();
        var notes = new RefusalNotes(logs.CreateLogger("x"), clock);

        for (var i = 0; i < 500; i++) notes.Refused();
        clock.Ticks += RefusalNotes.Every.Ticks - 1;
        notes.Refused();
        var only = Assert.Single(logs.Records);
        Assert.Equal(LogLevel.Warning, only.Level);
        Assert.Equal(1L, only["Refused"]);

        clock.Ticks += 1;
        notes.Refused();

        Assert.Equal(2, logs.Records.Count);
        Assert.Equal(501L, logs.Records.Last()["Refused"]);
    }
}
