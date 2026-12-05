namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// Nothing in the running code of <c>src/Api</c> can step around the budget filter (docs/SPEC.md 4.10):
/// no <c>IgnoreQueryFilters</c> and no raw SQL outside <c>Data/Migrations</c>, <c>ExecuteDelete</c> only in
/// <c>BudgetRemoval</c> and <c>UndoJournal</c>'s pruning, and <c>ExecuteUpdate</c> only on sign-in settings and the
/// day a person last used the app (<c>LastUsed</c>, one conditional update on the user row, docs/SPEC.md 4.1d). The one
/// place raw SQL runs is the snapshot taken before a migration (<c>Data/DatabaseSnapshot.cs</c>, docs/SPEC.md 6.2), on a
/// connection of its own to the server's maintenance database, never through Entity Framework.
/// </summary>
public class BudgetFilterSourceTests
{
    private static readonly string[] Forbidden =
        ["IgnoreQueryFilters", "FromSql", "ExecuteSql", "SqlQuery", ".Sql(", "CreateCommand", "DbCommand", "NpgsqlBatch", "CreateBatch"];

    /// <summary>Raw SQL on a connection of its own; allowed only in the snapshot file.</summary>
    private const string OwnConnectionCommand = "NpgsqlCommand";

    private static string ApiSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return Path.Combine(dir!.FullName, "src", "Api");
    }

    private static IEnumerable<(string Relative, string Text)> RunningCode()
    {
        var root = ApiSource();
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Relative.StartsWith("Data/Migrations/", StringComparison.Ordinal)
                && !f.Relative.StartsWith("obj/", StringComparison.Ordinal) && !f.Relative.StartsWith("bin/", StringComparison.Ordinal))
            .Select(f => (f.Relative, File.ReadAllText(f.Path)));
    }

    [Fact]
    public void No_running_code_ignores_query_filters_or_runs_raw_sql()
    {
        var files = RunningCode().ToList();
        Assert.NotEmpty(files);
        var found = files.SelectMany(f => Forbidden.Where(f.Text.Contains).Select(word => $"{f.Relative}: {word}")).ToList();
        Assert.True(found.Count == 0, "Found: " + string.Join(", ", found));
    }

    [Fact]
    public void Raw_sql_on_a_connection_of_its_own_runs_only_in_the_database_snapshot()
    {
        var files = RunningCode().ToList();
        Assert.Equal(["Data/DatabaseSnapshot.cs"],
            files.Where(f => f.Text.Contains(OwnConnectionCommand)).Select(f => f.Relative).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Execute_delete_is_used_only_by_budget_removal_and_execute_update_only_on_sign_in_settings_and_the_last_used_day()
    {
        var files = RunningCode().ToList();
        // UndoJournal prunes old undo steps (docs/SPEC.md 4.14), the one named exception besides BudgetRemoval.
        Assert.Equal(["Budgets/BudgetRemoval.cs", "Undo/UndoJournal.cs"],
            files.Where(f => f.Text.Contains("ExecuteDelete")).Select(f => f.Relative).Order(StringComparer.Ordinal));
        Assert.Equal(["Auth/LastUsed.cs", "Auth/SignInSettingsEndpoints.cs"],
            files.Where(f => f.Text.Contains("ExecuteUpdate")).Select(f => f.Relative).Order(StringComparer.Ordinal));
    }
}
