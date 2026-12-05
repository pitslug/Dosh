namespace Budgeting.Api.Tests.Data;

/// <summary>
/// What the snapshot's failed-migration rule rests on (docs/SPEC.md 6.2): it decides whether anything committed from the
/// migrations history table alone, which is right only while every migration runs in its own transaction. A migration
/// that suppresses its transaction could change the schema and fail before its history row lands, and the start would
/// then drop the only copy from before it.
/// </summary>
public class DatabaseSnapshotSourceTests
{
    private static string MigrationsFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return Path.Combine(dir!.FullName, "src", "Api", "Data", "Migrations");
    }

    [Fact]
    public void No_migration_suppresses_its_transaction()
    {
        var files = Directory.EnumerateFiles(MigrationsFolder(), "*.cs", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(files);

        var found = files.Where(f => File.ReadAllText(f).Contains("suppressTransaction", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName).ToList();

        Assert.True(found.Count == 0, "Found suppressTransaction in: " + string.Join(", ", found));
    }
}
