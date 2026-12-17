namespace Budgeting.Tray.Rules.Tests;

public class LeftoversTests
{
    [Fact]
    public void Both_reset_files_are_named_and_nothing_else_in_the_folder()
    {
        using var folder = new TestFolder();
        foreach (var name in new[] { "reset.txt", "reset-outcome.txt", "desktop.json", "update.json", "key-1.xml", "reset.txt.tmp" })
            File.WriteAllText(folder.File(name), "x");

        var deleted = Leftovers.ToDelete(folder.Path);

        Assert.Equal(new[] { folder.File("reset-outcome.txt"), folder.File("reset.txt") },
            deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_reset_file_that_is_not_there_is_not_named()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.File("reset-outcome.txt"), "applied");

        Assert.Equal([folder.File("reset-outcome.txt")], Leftovers.ToDelete(folder.Path));
    }

    [Fact]
    public void A_folder_that_is_not_there_has_nothing_to_delete()
    {
        using var folder = new TestFolder();
        Assert.Empty(Leftovers.ToDelete(folder.File("config")));
    }
}
