using System.Text.RegularExpressions;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Source guards for the moves list (owner, 3 December 2026): only the seven allocation writes (fund until next pay included, 6 December 2026; a hide and a group's hide included,
/// 4 December 2026), the allocations a category change moves with it (5 December 2026) and undo and redo write it, and no budget figure can read it.
/// </summary>
public partial class AllocationChangeSourceTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static List<(string Relative, string Text)> Code(string folder)
    {
        var root = Path.Combine(Root(), folder);
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Relative.StartsWith("obj/", StringComparison.Ordinal) && !f.Relative.StartsWith("bin/", StringComparison.Ordinal))
            .Select(f => (f.Relative, File.ReadAllText(f.Path)))
            .ToList();
    }

    [GeneratedRegex(@"\.WriteFor(?:Save|Move|FundFrom|Step|CategoryChange)Async\(")]
    private static partial Regex WriteCall();

    [Fact]
    public void Only_the_seven_allocation_writes_and_undo_or_redo_reach_the_moves_list_writer()
    {
        var files = Code("src/Api").Where(f => !f.Relative.StartsWith("Data/Migrations/", StringComparison.Ordinal)).ToList();
        var calls = files.Select(f => (f.Relative, Count: WriteCall().Matches(f.Text).Count)).Where(f => f.Count > 0)
            .OrderBy(f => f.Relative, StringComparer.Ordinal).ToList();
        // BudgetService: set an allocation, a move, fund a period, fund underfunded and fund until next pay (each from Unallocated, or from a category), and
        // a hide's clear-out, a group's hide's clear-out, and the allocations a category change moves with it (owner, 5 December
        // 2026). UndoService: undo and redo of any step holding allocations (one helper).
        Assert.Equal([("Budget/BudgetService.cs", 10), ("Undo/UndoService.cs", 1)], calls);
        // Only those two take the writer.
        Assert.Equal(["Budget/BudgetService.cs", "Undo/UndoService.cs"],
            files.Where(f => f.Text.Contains("AllocationLog log", StringComparison.Ordinal)).Select(f => f.Relative).Order(StringComparer.Ordinal));
        // Rows are added by the writer (which reads the last sequence), read by the read, and removed only with the whole budget (or with their category).
        Assert.Equal(["Budget/AllocationLog.cs", "Budget/AllocationMoves.cs", "Budgets/BudgetRemoval.cs"],
            files.Where(f => f.Text.Contains("Set<AllocationChange>", StringComparison.Ordinal)).Select(f => f.Relative).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_budget_snapshot_loader_and_the_engine_never_read_the_moves_list()
    {
        var snapshot = Code("src/Api").Single(f => f.Relative == "Budget/BudgetSnapshot.cs");
        Assert.Contains("class BudgetSnapshotLoader", snapshot.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("AllocationChange", snapshot.Text, StringComparison.Ordinal);
        var engine = Code("src/Engine");
        Assert.NotEmpty(engine);
        Assert.Empty(engine.Where(f => f.Text.Contains("AllocationChange", StringComparison.Ordinal)).Select(f => f.Relative));
    }
}
