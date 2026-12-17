namespace Budgeting.Tray.Rules.Tests;

public class RestartLimiterTests
{
    [Fact]
    public void Three_restarts_in_five_minutes_are_allowed_and_the_fourth_is_refused()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var limiter = new RestartLimiter(clock);

        Assert.True(limiter.TryRestart());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryRestart());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryRestart());
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(limiter.TryRestart());
    }

    [Fact]
    public void A_restart_is_allowed_again_once_the_first_is_five_minutes_old()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var limiter = new RestartLimiter(clock);
        Assert.True(limiter.TryRestart());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryRestart());
        Assert.True(limiter.TryRestart());

        clock.Advance(TimeSpan.FromMinutes(4) - TimeSpan.FromSeconds(1));
        Assert.False(limiter.TryRestart());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryRestart());
        Assert.False(limiter.TryRestart());
    }

    [Fact]
    public void A_refused_restart_does_not_count()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var limiter = new RestartLimiter(clock);
        for (var i = 0; i < 3; i++) Assert.True(limiter.TryRestart());
        for (var i = 0; i < 10; i++) Assert.False(limiter.TryRestart());

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(limiter.TryRestart());
    }

    [Fact]
    public void At_exactly_five_minutes_the_first_restart_has_aged_out()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var limiter = new RestartLimiter(clock);
        for (var i = 0; i < 3; i++) Assert.True(limiter.TryRestart());

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromTicks(1));
        Assert.False(limiter.TryRestart());

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(limiter.TryRestart());
    }

    [Fact]
    public void Putting_the_wall_clock_back_does_not_hold_restarts_back()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var limiter = new RestartLimiter(clock);
        for (var i = 0; i < 3; i++) Assert.True(limiter.TryRestart());

        clock.SetWallClock(new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero));
        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.True(limiter.TryRestart());
    }

    [Fact]
    public void Putting_the_wall_clock_forward_does_not_let_more_restarts_through()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var limiter = new RestartLimiter(clock);
        for (var i = 0; i < 3; i++) Assert.True(limiter.TryRestart());

        clock.SetWallClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));

        Assert.False(limiter.TryRestart());
    }
}
