using System.Text.RegularExpressions;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// docs/SPEC.md 4.15: no budget figure reads a transaction's relation to a schedule, because there is none. Scheduled items
/// never refer to transactions, and under <c>src/Api/Budget</c> only the files that load rows, build ledger entries, find
/// the first data month and list a category's latest transactions do.
/// </summary>
public partial class NeedsSourceTests
{
    [GeneratedRegex(@"\bTransactions?\b")]
    private static partial Regex TransactionWord();

    private static string ApiFolder(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return Path.Combine(dir!.FullName, "src", "Api", name);
    }

    private static List<string> FilesReferringToTransactions(string folder)
    {
        var root = ApiFolder(folder);
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(files);
        return files.Where(f => TransactionWord().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void No_file_under_Scheduled_refers_to_a_transaction()
    {
        Assert.Empty(FilesReferringToTransactions("Scheduled"));
    }

    [Fact]
    public void Under_Budget_only_the_snapshot_and_the_feature_refer_to_transactions()
    {
        // The computation takes the data months from the engine (owner, 3 December 2026), never from the rows. Days of cash
        // (docs/SPEC.md 4.30) reads the loaded rows for its window, spending and cash held, and no need or schedule. Getting
        // started (4.38) reads the loaded rows only to ask whether any is more than a starting balance or balancing row.
        // The whole budget (4.46) reads only the earliest row's date, for how many whole months there are.
        Assert.Equal(["BudgetFeature.cs", "BudgetSnapshot.cs", "DaysOfCash.cs", "GettingStarted.cs", "WholeBudget.cs"], FilesReferringToTransactions("Budget"));
    }
}
