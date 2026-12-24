using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The limit on wrong authenticator codes by person (docs/SPEC.md 4.45).</summary>
public class CodeThrottleTests
{
    private static readonly Guid Pat = Guid.NewGuid();
    private readonly ManualClock _clock = new() { Now = new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero) };
    private readonly CodeThrottle _throttle;

    public CodeThrottleTests() => _throttle = new CodeThrottle(_clock);

    private bool Wrong(CodePurpose purpose = CodePurpose.SignIn, Guid? user = null) => _throttle.TryBegin(user ?? Pat, purpose) is not null;

    [Fact]
    public void Five_wrong_codes_in_15_minutes_are_the_most_and_the_sixth_waits_for_the_window()
    {
        for (var i = 0; i < 5; i++) Assert.True(Wrong());
        Assert.False(Wrong());

        _clock.Now += TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1);
        Assert.False(Wrong());
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.True(Wrong());
    }

    [Fact]
    public void Ten_wrong_codes_in_24_hours_are_the_most_however_they_are_spread()
    {
        for (var i = 0; i < 10; i++)
        {
            Assert.True(Wrong());
            _clock.Now += TimeSpan.FromMinutes(20);
        }
        Assert.False(Wrong());
        _clock.Now += TimeSpan.FromHours(24) - TimeSpan.FromMinutes(200);
        Assert.True(Wrong());
    }

    [Fact]
    public void A_right_code_gives_its_place_back_and_clears_the_15_minute_count_but_not_the_days()
    {
        for (var i = 0; i < 4; i++) Assert.True(Wrong());
        _throttle.TryBegin(Pat, CodePurpose.SignIn)!.Right();
        for (var i = 0; i < 5; i++) Assert.True(Wrong()); // nine wrong in the day
        Assert.False(Wrong());
        _clock.Now += TimeSpan.FromMinutes(15);
        Assert.True(Wrong()); // the tenth
        _clock.Now += TimeSpan.FromMinutes(15);
        Assert.False(Wrong());
    }

    [Fact]
    public void A_code_never_judged_gives_its_place_back()
    {
        for (var i = 0; i < 20; i++) _throttle.TryBegin(Pat, CodePurpose.SignIn)!.NotJudged();
        for (var i = 0; i < 5; i++) Assert.True(Wrong());
        Assert.False(Wrong());
    }

    [Fact]
    public void A_place_given_back_after_its_window_ended_takes_nothing_off_the_next_one()
    {
        var held = _throttle.TryBegin(Pat, CodePurpose.SignIn)!;
        _clock.Now += TimeSpan.FromMinutes(15);
        for (var i = 0; i < 5; i++) Assert.True(Wrong());
        held.NotJudged();
        Assert.False(Wrong());
    }

    [Fact]
    public void Each_purpose_and_each_person_has_a_count_of_its_own()
    {
        for (var i = 0; i < 5; i++) Assert.True(Wrong(CodePurpose.FreshSignIn));
        Assert.False(Wrong(CodePurpose.FreshSignIn));
        Assert.True(Wrong(CodePurpose.SignIn));
        Assert.True(Wrong(CodePurpose.Confirm));
        Assert.True(Wrong(CodePurpose.FreshSignIn, Guid.NewGuid()));
    }

    [Fact]
    public void Expired_counts_are_swept_without_waiting_for_a_number_of_them()
    {
        for (var i = 0; i < 50; i++) Assert.True(Wrong(user: Guid.NewGuid()));
        Assert.Equal(50, _throttle.TrackedKeys);
        _clock.Now += TimeSpan.FromHours(24);
        Assert.True(Wrong());
        Assert.Equal(1, _throttle.TrackedKeys);
    }

    [Fact]
    public async Task Places_are_reserved_before_judging_so_attempts_at_once_cannot_pass_the_limit()
    {
        var places = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => Wrong())));
        Assert.Equal(5, places.Count(p => p));
    }
}
