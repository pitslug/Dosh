namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// A clock the test moves, with timers that fire as it passes their time, so a deadline (a check's, a download's) ends
/// exactly when the test says. Local time is UTC, so "today" never depends on the machine running the test.
/// </summary>
public sealed class StepClock(DateTimeOffset start) : TimeProvider
{
    private readonly List<StepTimer> timers = [];
    private DateTimeOffset now = start;
    private long ticks = 1_000_000;

    public override DateTimeOffset GetUtcNow() => now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Steps taken on the next timestamp reads, first first: a read moves time on by its step (no timer fires).</summary>
    public Queue<TimeSpan> StepsOnTimestamp { get; } = new();

    public override long GetTimestamp()
    {
        if (StepsOnTimestamp.TryDequeue(out var step)) Move(now + step);
        return ticks;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new StepTimer(this, callback, state);
        timer.Change(dueTime, period);
        lock (timers) timers.Add(timer);
        return timer;
    }

    /// <summary>Moves time on, firing every timer whose time comes within it, in order.</summary>
    public void Advance(TimeSpan by)
    {
        var end = now + by;
        while (true)
        {
            StepTimer? next;
            lock (timers) next = timers.Where(t => t.Due is { } due && due <= end).MinBy(t => t.Due);
            if (next is null) break;
            Move(next.Due!.Value);
            next.Fire();
        }
        Move(end);
    }

    private void Move(DateTimeOffset to)
    {
        if (to <= now) return;
        ticks += (to - now).Ticks;
        now = to;
    }

    private sealed class StepTimer(StepClock clock, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            this.period = period;
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + dueTime;
            return true;
        }

        public void Fire()
        {
            Due = period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero ? null : Due + period;
            callback(state);
        }

        public void Dispose()
        {
            Due = null;
            lock (clock.timers) clock.timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
