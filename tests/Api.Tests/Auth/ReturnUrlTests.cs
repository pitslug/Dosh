using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

public class ReturnUrlTests
{
    [Theory]
    [InlineData("/budget", "/budget")]
    [InlineData("/accounts/1?from=2026-11-01", "/accounts/1?from=2026-11-01")]
    [InlineData("/", "/")]
    public void A_normal_local_path_is_kept(string input, string expected)
    {
        Assert.Equal(expected, ReturnUrl.MakeSafe(input));
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example/")]
    [InlineData("evil.example")]
    [InlineData("/\t/evil.example")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_that_is_not_a_single_slash_local_path_becomes_the_root(string? input)
    {
        Assert.Equal("/", ReturnUrl.MakeSafe(input));
    }
}
