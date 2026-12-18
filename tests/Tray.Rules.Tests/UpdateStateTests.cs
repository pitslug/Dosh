using System.Text.Json;

namespace Budgeting.Tray.Rules.Tests;

public class UpdateStateTests
{
    [Fact]
    public void A_ready_update_is_written_as_its_version_alone()
    {
        using var folder = new TestFolder();
        UpdateState.WriteReady(folder.Path, "1.0.1");

        var path = folder.File("update.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("1.0.1", doc.RootElement.GetProperty("version").GetString());
        Assert.Single(doc.RootElement.EnumerateObject());
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_ready_update_replaces_the_last_one_and_a_stale_temporary_file()
    {
        using var folder = new TestFolder();
        UpdateState.WriteReady(folder.Path, "1.0.1");
        File.WriteAllText(folder.File("update.json.tmp"), "{\"vers");

        UpdateState.WriteReady(folder.Path, "1.0.2-test.4");

        using var doc = JsonDocument.Parse(File.ReadAllText(folder.File("update.json")));
        Assert.Equal("1.0.2-test.4", doc.RootElement.GetProperty("version").GetString());
    }

    [Theory]
    [InlineData("v1.0.1")]
    [InlineData("1.0")]
    [InlineData("1.0.1-dev.3+abc1234")]
    [InlineData("")]
    public void Only_a_release_or_test_version_is_written(string version)
    {
        using var folder = new TestFolder();
        Assert.Throws<ArgumentException>(() => UpdateState.WriteReady(folder.Path, version));
        Assert.False(File.Exists(folder.File("update.json")));
    }

    [Fact]
    public void Clearing_deletes_the_file_and_is_quiet_when_there_is_none()
    {
        using var folder = new TestFolder();
        UpdateState.WriteReady(folder.Path, "1.0.1");

        UpdateState.Clear(folder.Path);
        Assert.False(File.Exists(folder.File("update.json")));

        UpdateState.Clear(folder.Path);
    }

    // The same cases as ReleaseVersionsTests in tests/Api.Tests (docs/PLAN-next.md, U2): a test build is a release
    // version followed by -test.<n>.
    [Theory]
    [InlineData("0.11.3-test.7", true)]
    [InlineData("1.0.0-test.10", true)]
    [InlineData("1.0.0-test.9", true)]
    [InlineData("1.0.1-test.0", true)]
    [InlineData("1.0.0", false)]
    [InlineData("0.11.2", false)]
    [InlineData("0.11.2-dev.3+abc1234", false)]
    [InlineData("0.0.0-dev", false)]
    [InlineData("v1.0.1-test.1", false)]
    [InlineData("1.0-test.1", false)]
    [InlineData("01.0.0-test.1", false)]
    [InlineData("1.0.0-test.", false)]
    [InlineData("1.0.0-test.x", false)]
    [InlineData("1.0.0-test.01", false)]
    [InlineData("1.0.0-test.1+abc1234", false)]
    [InlineData("1.0.0-test.1\n", false)]
    [InlineData("", false)]
    public void A_test_build_is_a_release_version_with_a_test_number(string version, bool isTest)
    {
        Assert.Equal(isTest, UpdateState.IsTestBuild(version));
    }

    // Check for updates from the web page (docs/SPEC.md 4.36, owner 19 December 2026): the server reads the last check's
    // moment and outcome from update-check.json.
    [Theory]
    [InlineData(UpdateCheckOutcome.UpToDate, "upToDate")]
    [InlineData(UpdateCheckOutcome.NewlyReady, "found")]
    [InlineData(UpdateCheckOutcome.StillReady, "found")]
    [InlineData(UpdateCheckOutcome.Failed, "failed")]
    public void A_checks_outcome_is_written_whole_as_its_moment_and_one_word(UpdateCheckOutcome outcome, string word)
    {
        using var folder = new TestFolder();
        var at = new DateTimeOffset(2026, 12, 19, 1, 2, 3, 456, TimeSpan.Zero);
        File.WriteAllText(folder.File("update-check.json.tmp"), "{\"at");

        UpdateState.WriteCheck(folder.Path, at, outcome);

        var path = folder.File(UpdateState.CheckFileName);
        Assert.Equal("update-check.json", UpdateState.CheckFileName);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(["at", "outcome"], doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(at, doc.RootElement.GetProperty("at").GetDateTimeOffset());
        Assert.Equal(word, doc.RootElement.GetProperty("outcome").GetString());
        Assert.False(File.Exists(path + ".tmp"));
    }

    // The two records the page waits on during a download (review, 19 December 2026).
    [Theory]
    [InlineData("downloading")]
    [InlineData("downloadFailed")]
    public void A_downloads_record_is_written_whole_as_its_moment_and_one_word(string word)
    {
        using var folder = new TestFolder();
        var at = new DateTimeOffset(2026, 12, 19, 1, 2, 3, 456, TimeSpan.Zero);

        UpdateState.WriteCheck(folder.Path, at, word);

        using var doc = JsonDocument.Parse(File.ReadAllText(folder.File(UpdateState.CheckFileName)));
        Assert.Equal(at, doc.RootElement.GetProperty("at").GetDateTimeOffset());
        Assert.Equal(word, doc.RootElement.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Found")]
    [InlineData("newer")]
    public void Only_the_five_record_words_are_written(string word)
    {
        using var folder = new TestFolder();

        Assert.Throws<ArgumentException>(() => UpdateState.WriteCheck(folder.Path, DateTimeOffset.UnixEpoch, word));
        Assert.False(File.Exists(folder.File(UpdateState.CheckFileName)));
    }
}
