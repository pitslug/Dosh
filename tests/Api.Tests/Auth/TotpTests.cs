using System.Text;
using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The authenticator app's codes (docs/SPEC.md 4.45), against RFC 6238's own SHA-1 vectors (its eight digits' last six).</summary>
public class TotpTests
{
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    private static DateTimeOffset At(long unixSeconds) => DateTimeOffset.FromUnixTimeSeconds(unixSeconds);

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void The_codes_are_the_RFCs_leading_zeros_kept(long unixSeconds, string code)
    {
        Assert.Equal(code, Totp.CodeAt(RfcSecret, Totp.StepAt(At(unixSeconds))));
        Assert.Equal(unixSeconds / 30, Totp.Accept(RfcSecret, code, At(unixSeconds), lastStep: 0));
    }

    [Theory]
    [InlineData(-2, false)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void A_code_is_taken_for_its_step_and_the_one_either_side_and_no_further(int stepsAway, bool taken)
    {
        var now = At(1234567890);
        var step = Totp.StepAt(now) + stepsAway;
        Assert.Equal(taken ? step : null, Totp.Accept(RfcSecret, Totp.CodeAt(RfcSecret, step), now, lastStep: 0));
    }

    [Fact]
    public void A_code_is_taken_only_for_a_step_later_than_the_last_one_accepted()
    {
        var now = At(1234567890);
        var step = Totp.StepAt(now);
        var code = Totp.CodeAt(RfcSecret, step);

        Assert.Equal(step, Totp.Accept(RfcSecret, code, now, lastStep: step - 1));
        Assert.Null(Totp.Accept(RfcSecret, code, now, lastStep: step));
        Assert.Null(Totp.Accept(RfcSecret, code, now, lastStep: step + 1));
    }

    [Fact]
    public void A_code_that_two_steps_share_is_taken_for_the_later_one_so_it_never_passes_twice()
    {
        // The first pair of neighbouring steps with one code, for the RFC's secret.
        var first = 1L;
        while (Totp.CodeAt(RfcSecret, first) != Totp.CodeAt(RfcSecret, first + 1)) first++;
        var code = Totp.CodeAt(RfcSecret, first);
        var now = At(first * 30);

        var taken = Totp.Accept(RfcSecret, code, now, lastStep: 0);

        Assert.Equal(first + 1, taken);
        Assert.Null(Totp.Accept(RfcSecret, code, now, taken!.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("28708")]
    [InlineData("2870820")]
    [InlineData("28708a")]
    public void Anything_but_six_digits_is_no_code(string text) => Assert.Null(Totp.Accept(RfcSecret, text, At(59), lastStep: 0));

    [Fact]
    public void A_new_secret_is_20_random_bytes_and_is_written_in_base_32_without_padding()
    {
        var secret = Totp.NewSecret();
        Assert.Equal(20, secret.Length);
        Assert.NotEqual(secret, Totp.NewSecret());
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.Base32(RfcSecret));
    }

    [Fact]
    public void The_address_an_authenticator_app_reads_has_each_part_escaped() =>
        Assert.Equal(
            "otpauth://totp/Our%20Budget%20%26%20Co:pat%2Bone?secret=ABC234&issuer=Our%20Budget%20%26%20Co&algorithm=SHA1&digits=6&period=30",
            Totp.Uri("Our Budget & Co", "pat+one", "ABC234"));
}
