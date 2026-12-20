using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>How many of the phone app's codes are kept, and for how long (docs/SPEC.md 4.41).</summary>
public class AppSignInCodesTests
{
    private static AppSignIn SignIn() => new(new string('c', 43), Guid.NewGuid(), Guid.NewGuid(), "stamp");

    [Fact]
    public void At_most_100_codes_are_kept_and_the_oldest_goes_first()
    {
        var codes = new AppSignInCodes(new ManualClock());
        var made = Enumerable.Range(0, 101).Select(_ => SignIn()).Select(s => (SignIn: s, Code: codes.Make(s))).ToList();

        Assert.Equal(100, codes.Count);
        Assert.Null(codes.Take(made[0].Code));
        Assert.Equal(made[1].SignIn, codes.Take(made[1].Code));
        Assert.Equal(made[100].SignIn, codes.Take(made[100].Code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Expired_codes_are_removed_on_every_use_without_being_asked_for(bool byTaking)
    {
        var clock = new ManualClock();
        var codes = new AppSignInCodes(clock);
        for (var i = 0; i < 5; i++) codes.Make(SignIn());
        clock.Now += AppSignInCodes.Lifetime;

        if (byTaking) codes.Take(null);
        else codes.Make(SignIn());

        Assert.Equal(byTaking ? 0 : 1, codes.Count);
    }

    [Fact]
    public void A_clock_set_back_does_not_keep_a_code_alive()
    {
        var clock = new ManualClock();
        var codes = new AppSignInCodes(clock);
        var code = codes.Make(SignIn());
        clock.Now -= TimeSpan.FromHours(1);

        Assert.Null(codes.Take(code));
    }

    /// <summary>The pair RFC 7636 (PKCE, appendix B) prints, so the app and the server cannot drift apart: the hash is of the secret's text, not of the bytes it stands for.</summary>
    [Fact]
    public void The_challenge_is_the_sha_256_of_the_secrets_text_as_pkce_has_it()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

        Assert.True(AppSignInCodes.IsChallenge(challenge));
        Assert.True(AppSignInCodes.Matches(verifier, challenge));
        Assert.False(AppSignInCodes.Matches(challenge, challenge));
    }
}
