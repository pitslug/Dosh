using System.Text.RegularExpressions;
using Budgeting.Engine.Needs;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// Every kind of <see cref="Need"/> the engine has is named in spare's one-pass check (<c>src/Engine/Needs/Spare.cs</c>):
/// either as a case of <c>LimitIn</c> or in the list of kinds whose later months read no carry. A kind named in neither is
/// judged by the slow search, which is right but walks every later month once per step, so a new kind is noticed here.
/// </summary>
public class SpareKindsSourceTests
{
    private static string SpareSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "src", "Engine", "Needs", "Spare.cs"));
    }

    [Fact]
    public void Every_need_kind_has_a_one_pass_rule_or_is_listed_as_reading_no_carry()
    {
        var source = SpareSource();
        var noCarry = Regex.Match(source, @"if \(need is (?<list>[^\r\n]*)\)\s*return upTo;");
        Assert.True(noCarry.Success, "the list of kinds that read no carry was not found");
        var kinds = typeof(Need).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Need)) && !t.IsAbstract).Select(t => t.Name).ToList();
        Assert.Contains(nameof(BillNeed), kinds);
        foreach (var kind in kinds)
        {
            var hasCase = Regex.IsMatch(source, $@"case {kind}\b");
            var listed = Regex.IsMatch(noCarry.Groups["list"].Value, $@"\b{kind}\b");
            Assert.True(hasCase || listed, $"{kind} has no rule in Spare.LimitIn and is not listed as reading no carry");
        }
    }
}
