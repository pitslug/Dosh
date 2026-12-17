using Budgeting.Api.About;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// Version shapes and their order (docs/SPEC.md 4.16 and 4.36): a release is <c>X.Y.Z</c>, a Windows test build
/// <c>X.Y.Z-test.n</c>, and the order is semantic-version order, so a dev build sorts below the release it leads to and a
/// test build between releases. Only a release or test version above the running one is ever offered.
/// </summary>
public class ReleaseVersionsTests
{
    [Theory]
    [InlineData("0.0.0", true)]
    [InlineData("1.0.0", true)]
    [InlineData("10.20.30", true)]
    [InlineData("01.0.0", false)]
    [InlineData("1.00.0", false)]
    [InlineData("1.0", false)]
    [InlineData("v1.0.0", false)]
    [InlineData("1.0.0-test.1", false)]
    [InlineData("1.0.0+abc", false)]
    [InlineData("1.0.0\n", false)]
    [InlineData(" 1.0.0", false)]
    [InlineData("1.0.0 ", false)]
    [InlineData("", false)]
    [InlineData("1.0.\u0663", false)]
    public void A_release_is_exactly_three_numbers_with_no_leading_zeros(string version, bool release) =>
        Assert.Equal(release, ReleaseVersions.IsRelease(version));

    [Theory]
    [InlineData("1.0.1-test.7", true)]
    [InlineData("1.0.1-test.0", true)]
    [InlineData("1.0.1-test.07", false)]
    [InlineData("1.0.1-test", false)]
    [InlineData("1.0.1-test.", false)]
    [InlineData("1.0.1-dev.3", false)]
    [InlineData("1.0.1-test.3+abc", false)]
    [InlineData("1.0.1", false)]
    [InlineData("1.0.1-test.3\n", false)]
    public void A_test_version_is_a_release_shape_and_test_and_a_number(string version, bool test) =>
        Assert.Equal(test, ReleaseVersions.IsTest(version));

    [Fact]
    public void Versions_sort_in_semantic_version_order()
    {
        string[] ascending = ["0.0.0-dev", "0.11.2-dev.3+abc1234", "0.11.2", "0.11.3-test.7", "0.11.3", "1.0.0-test.9", "1.0.0-test.10", "1.0.0", "1.0.1", "1.2.0", "2.0.0"];
        for (var i = 0; i < ascending.Length; i++)
            for (var j = 0; j < ascending.Length; j++)
                Assert.True(Math.Sign(ReleaseVersions.Compare(ascending[i], ascending[j])) == Math.Sign(i.CompareTo(j)),
                    $"{ascending[i]} against {ascending[j]}");
    }

    [Fact]
    public void Numeric_parts_compare_as_numbers_not_text()
    {
        Assert.True(ReleaseVersions.Compare("1.0.0-test.10", "1.0.0-test.9") > 0);
        Assert.True(ReleaseVersions.Compare("1.10.0", "1.9.0") > 0);
        Assert.True(ReleaseVersions.Compare("0.11.3", "0.9.30") > 0);
    }

    [Fact]
    public void Build_metadata_is_ignored()
    {
        Assert.Equal(0, ReleaseVersions.Compare("1.0.1-dev.3+abc1234", "1.0.1-dev.3+def5678"));
        Assert.True(ReleaseVersions.Compare("1.0.1", "1.0.1-dev.3+abc1234") > 0);
    }

    [Theory]
    [InlineData("1.0.0", "1.0.1", "1.0.1")]
    [InlineData("1.0.0", "1.0.1-test.3", "1.0.1-test.3")]
    [InlineData("0.0.0-dev", "0.1.0", "0.1.0")]
    [InlineData("0.11.2-dev.3+abc1234", "0.11.2", "0.11.2")]
    [InlineData("1.0.1-test.3", "1.0.1", "1.0.1")]
    [InlineData("1.0.0", "1.0.0", null)]
    [InlineData("1.0.1", "1.0.0", null)]
    [InlineData("1.0.1", "1.0.1-test.3", null)]
    [InlineData("1.0.0", "v1.0.1", null)]
    [InlineData("1.0.0", "1.0", null)]
    [InlineData("1.0.0", "01.0.0", null)]
    [InlineData("1.0.0", "1.0.1-dev.2+abc", null)]
    [InlineData("1.0.0", "", null)]
    [InlineData("1.0.0", null, null)]
    public void Newer_offers_only_a_release_or_test_version_above_the_running_one(string running, string? candidate, string? expected) =>
        Assert.Equal(expected, ReleaseVersions.Newer(running, candidate));

    [Fact]
    public void A_running_version_that_does_not_read_as_a_version_is_offered_nothing()
    {
        Assert.Null(ReleaseVersions.Newer("not-a-version", "1.0.1"));
        Assert.Null(ReleaseVersions.Newer("", "1.0.1"));
    }
}
