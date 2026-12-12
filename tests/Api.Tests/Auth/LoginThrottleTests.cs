using System.Net;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Http;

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
    [Fact]
    public void A_username_longer_than_any_account_can_have_counts_against_the_address_and_is_never_kept()
    {
        var throttle = new LoginThrottle(new ManualClock());
        var huge = new string('A', 1_000_000);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress; i++) Assert.True(throttle.TryBeginAttempt(huge + i, Attacker));

        Assert.Equal(1, throttle.TrackedKeys); // the address alone
        Assert.False(throttle.TryBeginAttempt("SOMEONE", Attacker));
        throttle.RecordSuccess(huge, Attacker);
        throttle.CancelAttempt(huge, Attacker);
        Assert.Equal(1, throttle.TrackedKeys);
    }

    [Fact]
    public void A_username_of_the_longest_allowed_length_is_still_counted_for_itself()
    {
        var throttle = new LoginThrottle(new ManualClock());
        var longest = new string('A', UsernameRules.MaxLength);
        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++) Assert.True(throttle.TryBeginAttempt(longest, Owner));

        Assert.False(throttle.TryBeginAttempt(longest, Owner));
        Assert.Equal(2, throttle.TrackedKeys);
    }

    [Fact]
    public void Expired_entries_are_removed_without_waiting_for_many_keys()
    {
        var clock = new ManualClock();
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < 10; i++) throttle.TryBeginAttempt($"GUESS{i}", Attacker);
        Assert.Equal(11, throttle.TrackedKeys);

        clock.Now += LoginThrottle.Window;
        throttle.TryBeginAttempt("SOMEONE", Owner);

        Assert.Equal(2, throttle.TrackedKeys);
    }

    private static string AddressOf(string ip)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        return ClientAddress.Of(http);
    }

    [Fact]
    public void An_IPv6_address_is_keyed_on_its_64_bit_prefix()
    {
        Assert.Equal(AddressOf("2001:db8:1:2::1"), AddressOf("2001:db8:1:2:ffff:eeee:dddd:cccc"));
        Assert.NotEqual(AddressOf("2001:db8:1:2::1"), AddressOf("2001:db8:1:3::1"));
        Assert.Equal("2001:db8:1:2::/64", AddressOf("2001:db8:1:2:aaaa::9"));
    }

    [Fact]
    public void An_IPv4_address_and_its_IPv6_mapped_form_are_one_key()
    {
        Assert.Equal("198.51.100.7", AddressOf("198.51.100.7"));
        Assert.Equal("198.51.100.7", AddressOf("::ffff:198.51.100.7"));
        Assert.NotEqual(AddressOf("198.51.100.7"), AddressOf("198.51.100.8"));
    }
}
