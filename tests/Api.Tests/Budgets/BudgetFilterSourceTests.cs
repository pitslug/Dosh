namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// Nothing in the running code of <c>src/Api</c> can step around the budget filter (docs/SPEC.md 4.10):
/// no <c>IgnoreQueryFilters</c> and no raw SQL outside <c>Data/Migrations</c>, <c>ExecuteDelete</c> only in
/// <c>BudgetRemoval</c> and <c>UndoJournal</c>'s pruning, and <c>ExecuteUpdate</c> only on sign-in settings and the
/// day a person last used the app (<c>LastUsed</c>, one conditional update on the user row, docs/SPEC.md 4.1d). The one
/// place raw SQL runs is the snapshot taken before a migration (<c>Data/DatabaseSnapshot.cs</c>, docs/SPEC.md 6.2), on a
/// connection of its own to the server's maintenance database, never through Entity Framework. On sqlite, the command
/// API (<c>CreateCommand</c>) runs only in <c>Data/SqliteFile.cs</c>, for the pragmas and checks of docs/SPEC.md 4.33.
/// </summary>
public class BudgetFilterSourceTests
{
    private static readonly string[] Forbidden =
        ["IgnoreQueryFilters", "FromSql", "ExecuteSql", "SqlQuery", ".Sql(", "CreateCommand", "DbCommand", "NpgsqlBatch", "CreateBatch"];

    /// <summary>Raw SQL on a connection of its own; allowed only in the snapshot file.</summary>
    private const string OwnConnectionCommand = "NpgsqlCommand";

    /// <summary>The one file allowed the command API on sqlite (docs/SPEC.md 4.33), for <see cref="SqliteCommandApi"/> only.</summary>
    private const string SqliteFile = "Data/SqliteFile.cs";

    private static readonly string[] SqliteCommandApi = ["CreateCommand", "ExecuteNonQuery", "ExecuteScalar"];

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
        var found = files.SelectMany(f => Forbidden
                .Where(word => f.Text.Contains(word) && !(f.Relative == SqliteFile && SqliteCommandApi.Contains(word)))
                .Select(word => $"{f.Relative}: {word}"))
            .ToList();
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
    public void The_sqlite_command_api_is_used_only_in_the_sqlite_file()
    {
        var files = RunningCode().ToList();
        Assert.Contains(files, f => f.Relative == SqliteFile && f.Text.Contains("CreateCommand"));
        // The snapshot file runs its own NpgsqlCommand (above); CreateCommand stays forbidden there too.
        var elsewhere = files.Where(f => f.Relative != SqliteFile && f.Relative != "Data/DatabaseSnapshot.cs")
            .SelectMany(f => SqliteCommandApi.Where(f.Text.Contains).Select(word => $"{f.Relative}: {word}")).ToList();
        Assert.Empty(elsewhere);
    }

    /// <summary>Start-up migrates on both providers (docs/SPEC.md 4.33): nothing builds a schema from the model.</summary>
    [Fact]
    public void Nothing_in_the_api_creates_a_schema_from_the_model()
    {
        var root = ApiSource();
        var found = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Relative.StartsWith("obj/", StringComparison.Ordinal) && !f.Relative.StartsWith("bin/", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f.Path).Contains("EnsureCreated"))
            .Select(f => f.Relative)
            .ToList();
        Assert.Empty(found);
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
