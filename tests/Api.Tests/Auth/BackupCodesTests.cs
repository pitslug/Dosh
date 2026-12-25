using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>How a typed code is read, and what a backup code is (docs/SPEC.md 4.45).</summary>
public class BackupCodesTests
{
    [Fact]
    public void A_set_is_ten_different_codes_of_four_fours_from_the_alphabet()
    {
        var codes = BackupCodes.NewSet();
        Assert.Equal(10, codes.Distinct().Count());
        foreach (var code in codes)
        {
            Assert.Matches("^[0-9abcdefghjkmnpqrstvwxyz]{4}(-[0-9abcdefghjkmnpqrstvwxyz]{4}){3}$", code);
            Assert.Equal(code.Replace("-", ""), BackupCodes.Read(code).Backup);
        }
    }

    [Theory]
    [InlineData("0a1b-2c3d-4e5f-6g7h")]
    [InlineData("0A1B2C3D4E5F6G7H")]
    [InlineData(" oalb 2c3d - 4e5f 6g7h ")]
    [InlineData("OaIb2c3d4e5f6g7h")]
    [InlineData("oaib2c3d4e5f6g7h")]
    [InlineData("0aLb2c3d4e5f6g7h")]
    public void Case_spaces_and_hyphens_do_not_matter_and_letters_that_look_like_digits_are_those_digits(string typed) =>
        Assert.Equal((null, "0a1b2c3d4e5f6g7h"), BackupCodes.Read(typed));

    [Theory]
    [InlineData("012345")]
    [InlineData("012 345")]
    [InlineData(" 012-345 ")]
    public void Six_digits_are_an_apps_code(string typed) => Assert.Equal(("012345", null), BackupCodes.Read(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("l2345o")]
    [InlineData("\u0661\u0662\u0663\u0664\u0665\u0666")]
    [InlineData("0a1b2c3d4e5f6g7")]
    [InlineData("0a1b2c3d4e5f6g7hh")]
    [InlineData("0a1b2c3d4e5f6g7u")]
    [InlineData("0a1b2c3d4e5f6g7\u212a")]
    public void Anything_else_is_neither(string? typed) => Assert.Equal((null, null), BackupCodes.Read(typed));

    [Fact]
    public void Text_too_long_to_be_a_code_is_not_read_even_if_it_is_only_padding() =>
        Assert.Equal((null, null), BackupCodes.Read("012345" + new string(' ', BackupCodes.MaxTyped)));
}
