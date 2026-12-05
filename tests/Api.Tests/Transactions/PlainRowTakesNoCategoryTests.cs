using System.Text.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// "A plain row outside the budget takes no category" is one rule, <see cref="TransactionRules.PlainRowTakesNoCategory"/>
/// (a plain row on a loan; owner, 1 December 2026). The shape check, the importer's planner, the attention count's narrowing
/// and the register's flag (<see cref="TransactionRules.TakesNoCategory"/>) all ask it; the web client and its fixtures
/// mirror it from one table of cases (<c>src/web/src/register/plainRowTakesNoCategory.cases.json</c>) that this checks.
/// </summary>
public class PlainRowTakesNoCategoryTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }

    private static string Word(AccountGroup group) => JsonNamingPolicy.CamelCase.ConvertName(group.ToString());

    [Fact]
    public void The_cases_the_web_client_mirrors_are_the_server_rule_for_every_account_group()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "web", "src", "register", "plainRowTakesNoCategory.cases.json")));
        var cases = file.RootElement.GetProperty("cases").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetBoolean());

        Assert.Equal(Enum.GetValues<AccountGroup>().Select(Word).Order(), cases.Keys.Order());
        foreach (var group in Enum.GetValues<AccountGroup>())
            Assert.True(cases[Word(group)] == TransactionRules.PlainRowTakesNoCategory(group), $"{group}: the cases file and the server disagree");
    }

    [Fact]
    public void Only_a_plain_row_on_a_loan_takes_no_category()
    {
        Assert.True(TransactionRules.PlainRowTakesNoCategory(AccountGroup.Loan));
        Assert.False(TransactionRules.PlainRowTakesNoCategory(AccountGroup.Cash));
        Assert.False(TransactionRules.PlainRowTakesNoCategory(AccountGroup.Credit));
        // A tracking account's rows are never flagged (TakesNoCategory), but the shape check still asks a plain one for a category.
        Assert.False(TransactionRules.PlainRowTakesNoCategory(AccountGroup.Tracking));
    }

    [Fact]
    public void The_register_flag_exempts_anything_on_a_tracking_account_and_a_plain_row_the_rule_exempts()
    {
        foreach (var group in Enum.GetValues<AccountGroup>())
        {
            Assert.True(TransactionRules.TakesNoCategory(group, null) == (group == AccountGroup.Tracking || TransactionRules.PlainRowTakesNoCategory(group)),
                $"{group}, plain row");
            foreach (var other in Enum.GetValues<AccountGroup>())
                Assert.True(TransactionRules.TakesNoCategory(group, other) == (group == AccountGroup.Tracking), $"{group} with {other}");
        }
    }

    [Fact]
    public void The_shape_check_lets_an_uncategorised_cleared_plain_row_stand_exactly_where_the_rule_does_from_every_caller_that_judges_it()
    {
        foreach (var group in Enum.GetValues<AccountGroup>())
        {
            var account = new ShapeAccount(Guid.NewGuid(), "Account " + group, group, false);
            var accounts = new Dictionary<Guid, ShapeAccount> { [account.Id] = account };
            var categories = new Dictionary<Guid, ShapeCategory>();
            var draft = new ShapeDraft(account.Id, null, -1000, null, false, TransactionState.Cleared, null) { OtherLeg = OtherLeg.None };
            var existing = new ShapeExisting(account.Id, null, TransactionState.Cleared, false);
            var expected = TransactionRules.PlainRowTakesNoCategory(group);

            foreach (var mode in new[] { ShapeMode.HandNew, ShapeMode.HandEdit, ShapeMode.Import, ShapeMode.Restore })
            {
                var refusal = TransactionShape.Check(draft, mode, accounts, categories, mode == ShapeMode.HandNew ? null : existing);
                Assert.True((refusal is null) == expected, $"{group}, {mode}: {refusal?.Rule.ToString() ?? "accepted"}");
                if (refusal is not null)
                    Assert.Contains(refusal.Rule, new[] { ShapeRule.CategoryRequired, ShapeRule.ClearedNeedsCategory });
            }
        }
    }

    [Fact]
    public void Every_server_place_that_judges_a_plain_row_asks_the_one_rule_and_none_restates_it()
    {
        var root = Path.Combine(RepoRoot(), "src", "Api");
        string Read(params string[] parts) => File.ReadAllText(Path.Combine([root, .. parts]));

        Assert.Contains("TransactionRules.PlainRowTakesNoCategory(", Read("Transactions", "TransactionShape.cs"));
        Assert.Contains("TransactionRules.PlainRowTakesNoCategory(", Read("Import", "ImportPlanner.cs"));
        Assert.Contains("TransactionRules.PlainRowTakesNoCategory(", Read("Accounts", "AccountAttention.cs"));
        var rules = Read("Transactions", "TransactionRules.cs");
        var takesNoCategory = rules[rules.IndexOf("public static bool TakesNoCategory(", StringComparison.Ordinal)..];
        Assert.Contains("PlainRowTakesNoCategory(", takesNoCategory[..takesNoCategory.IndexOf(';')]);

        // The old ways of saying it: a loan with no other account or transfer, or the register's flag asked about a plain row.
        var restated = new Regex(
            @"AccountGroup\.Loan\s*&&\s*[\w.?]*(other|transfer)[\w.?]*\s+is\s+null|[\w.?]*(other|transfer)[\w.?]*\s+is\s+null\s*&&\s*[\w.?]+\s*==\s*AccountGroup\.Loan|TakesNoCategory\([^,()]+,\s*null\)",
            RegexOptions.IgnoreCase);
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains(Path.DirectorySeparatorChar + "Migrations" + Path.DirectorySeparatorChar)) continue;
            if (Path.GetFileName(path) == "TransactionRules.cs") continue;
            var match = restated.Match(File.ReadAllText(path));
            Assert.False(match.Success, $"{Path.GetRelativePath(root, path)} restates the plain-row rule: {match.Value}");
        }
    }
}
