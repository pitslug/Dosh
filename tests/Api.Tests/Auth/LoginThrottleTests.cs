using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

public class LoginThrottleTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_username_is_blocked_after_the_failure_limit_and_released_when_the_window_passes()
    {
        var clock = new ManualClock();
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsername; i++) throttle.RecordFailure("SOMEONE", $"192.0.2.{i}");

        Assert.True(throttle.IsBlocked("SOMEONE", "192.0.2.200"));
        Assert.False(throttle.IsBlocked("SOMEONE.ELSE", "192.0.2.200"));

        clock.Now += LoginThrottle.Window;
        Assert.False(throttle.IsBlocked("SOMEONE", "192.0.2.200"));
    }

    [Fact]
    public void A_success_clears_the_usernames_failures()
    {
        var throttle = new LoginThrottle(new ManualClock());
        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsername - 1; i++) throttle.RecordFailure("SOMEONE", "192.0.2.1");
        throttle.RecordSuccess("SOMEONE");
        throttle.RecordFailure("SOMEONE", "192.0.2.1");
        Assert.False(throttle.IsBlocked("SOMEONE", "192.0.2.9"));
    }
}
