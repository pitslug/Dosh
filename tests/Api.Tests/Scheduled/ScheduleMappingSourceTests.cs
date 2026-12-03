namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// A stored row's engine schedule is built only through <c>ScheduleMapping.TryToEngine</c>, which answers null for a row
/// holding a word the app does not know (docs/SPEC.md 4.9): no running code outside <c>ScheduleMapping</c> calls the raw
/// conversion, so no reader can build a schedule from an unreadable row and throw.
/// </summary>
public class ScheduleMappingSourceTests
{
    private static IEnumerable<(string Relative, string Text)> RunningCode()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        var root = Path.Combine(dir!.FullName, "src", "Api");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Relative.StartsWith("Data/Migrations/", StringComparison.Ordinal)
                && !f.Relative.StartsWith("obj/", StringComparison.Ordinal) && !f.Relative.StartsWith("bin/", StringComparison.Ordinal))
            .Select(f => (f.Relative, File.ReadAllText(f.Path)));
    }

    [Fact]
    public void No_code_outside_the_mapping_builds_an_engine_schedule_from_a_row_without_the_readability_guard()
    {
        var files = RunningCode().ToList();
        Assert.Contains(files, f => f.Relative == "Scheduled/ScheduleMapping.cs");
        var found = files.Where(f => f.Relative != "Scheduled/ScheduleMapping.cs" && f.Text.Contains("ScheduleMapping.ToEngine(", StringComparison.Ordinal))
            .Select(f => f.Relative).ToList();
        Assert.True(found.Count == 0, "Calls the raw conversion: " + string.Join(", ", found));
    }
}
