namespace Budgeting.Api.Tests.Data;

/// <summary>
/// <c>BudgetService.IsSerialisationClash</c> is also true for a sqlite lock wait that ran out (docs/SPEC.md 4.33), but such a
/// wait is never retried or worded as another person's change: every catch that names the clash check has a busy catch
/// (<c>IsDatabaseBusy</c>) just before it.
/// </summary>
public sealed class BusyCheckSourceTests
{
    private static string ApiSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return Path.Combine(dir!.FullName, "src", "Api");
    }

    [Fact]
    public void Every_catch_that_names_the_clash_check_has_a_busy_catch_before_it()
    {
        var root = ApiSource();
        var found = 0;
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimStart();
                if (!line.StartsWith("catch", StringComparison.Ordinal) || !line.Contains("IsSerialisationClash(", StringComparison.Ordinal)) continue;
                found++;
                // The busy catch is the catch right before this one: its block is a few lines long.
                var before = lines.Skip(Math.Max(0, i - 8)).Take(Math.Min(i, 8));
                if (!before.Any(l => l.TrimStart().StartsWith("catch", StringComparison.Ordinal) && l.Contains("IsDatabaseBusy(", StringComparison.Ordinal)))
                    missing.Add($"{relative}:{i + 1}");
            }
        }

        // Three since the other writers share Infrastructure/Serialisable.cs's one catch: its own, closing an account and the YNAB import.
        Assert.True(found >= 3, $"Only {found} clash catches found; the search is not reading the source.");
        Assert.True(missing.Count == 0, "No busy catch before: " + string.Join(", ", missing));
    }
}
