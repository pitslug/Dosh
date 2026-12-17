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
}
