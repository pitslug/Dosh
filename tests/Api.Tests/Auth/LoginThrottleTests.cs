using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

public class LoginThrottleTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const string Attacker = "198.51.100.1";
    private const string Owner = "198.51.100.2";

    [Fact]
    public void An_address_is_blocked_for_a_username_after_the_limit_and_released_when_the_window_passes()
    {
        var clock = new ManualClock();
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++) Assert.True(throttle.TryBeginAttempt("SOMEONE", Attacker));

        Assert.False(throttle.TryBeginAttempt("SOMEONE", Attacker));

        clock.Now += LoginThrottle.Window;
        Assert.True(throttle.TryBeginAttempt("SOMEONE", Attacker));
    }

    [Fact]
    public void A_stranger_reaching_the_limit_does_not_lock_the_user_out_from_another_address()
    {
        var throttle = new LoginThrottle(new ManualClock());
        while (throttle.TryBeginAttempt("SOMEONE", Attacker)) { }

        Assert.True(throttle.TryBeginAttempt("SOMEONE", Owner));
    }

    [Fact]
    public void One_address_is_blocked_after_the_limit_across_many_usernames()
    {
        var throttle = new LoginThrottle(new ManualClock());
        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress; i++) Assert.True(throttle.TryBeginAttempt($"GUESS{i}", Attacker));

        Assert.False(throttle.TryBeginAttempt("ANOTHER", Attacker));
        Assert.True(throttle.TryBeginAttempt("ANOTHER", Owner));
    }

    [Fact]
    public void A_success_clears_the_pairs_failures()
    {
        var throttle = new LoginThrottle(new ManualClock());
        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress - 1; i++) throttle.TryBeginAttempt("SOMEONE", Owner);
        throttle.TryBeginAttempt("SOMEONE", Owner);
        throttle.RecordSuccess("SOMEONE", Owner);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++) Assert.True(throttle.TryBeginAttempt("SOMEONE", Owner));
    }

    [Fact]
    public void A_success_still_counts_against_the_address_limit()
    {
        var throttle = new LoginThrottle(new ManualClock());
        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress - 1; i++) Assert.True(throttle.TryBeginAttempt($"GUESS{i}", Attacker));
        Assert.True(throttle.TryBeginAttempt("OWN.ACCOUNT", Attacker));
        throttle.RecordSuccess("OWN.ACCOUNT", Attacker);

        Assert.False(throttle.TryBeginAttempt("ANOTHER.GUESS", Attacker));
    }

    [Fact]
    public void A_cancelled_attempt_uses_up_nothing()
    {
        var throttle = new LoginThrottle(new ManualClock());
        for (var i = 0; i < 50; i++)
        {
            Assert.True(throttle.TryBeginAttempt("SOMEONE", Owner));
            throttle.CancelAttempt("SOMEONE", Owner);
        }
    }
}
