using System.Text.Json;
using System.Text.RegularExpressions;

namespace Budgeting.Engine.Tests;

/// <summary>
/// The .NET version everything here runs on is one, and one that still gets security fixes. Dosh 1.0.0 was built on .NET 8
/// after its support had ended, because nothing checked.
/// </summary>
public class SupportedRuntimeTests
{
    /// <summary>
    /// When each version stops getting fixes, from https://dotnet.microsoft.com/platform/support/policy/dotnet-core (read
    /// 20 December 2026). A version joins with its date from that page, in the change that moves to it.
    /// </summary>
    private static readonly Dictionary<int, DateOnly> EndOfSupport = new() { [10] = new DateOnly(2028, 11, 14) };

    /// <summary>How long before the end this starts to fail: time to move and release.</summary>
    private const int DaysOfWarning = 90;

    [Fact]
    public void Every_project_the_image_the_build_kit_and_the_tools_name_the_same_dotnet_version()
    {
        var named = Named();
        Assert.Contains(named, n => n.File == "Dockerfile");
        Assert.Contains(named, n => n.File == "global.json");
        Assert.Contains(named, n => n.File == "ci.yml");
        Assert.True(named.Count(n => n.File.EndsWith(".csproj", StringComparison.Ordinal)) >= 8, "Some projects were not read.");
        Assert.True(named.Select(n => n.Major).Distinct().Count() == 1, string.Join("; ", named.Select(n => $"{n.File}: {n.Major}")));
    }

    [Fact]
    public void The_dotnet_version_is_still_supported_and_not_about_to_stop_being() =>
        Assert.True(IsSafeOn(Named()[0].Major, DateOnly.FromDateTime(DateTime.UtcNow)),
            $".NET {Named()[0].Major} has ended, ends within {DaysOfWarning} days, or has no end-of-support date here. Move to a supported version.");

    [Theory]
    [InlineData(10, "2028-08-15", true)]
    [InlineData(10, "2028-08-17", false)]
    [InlineData(10, "2029-01-01", false)]
    [InlineData(8, "2024-01-01", false)] // not listed: never taken as supported
    public void A_version_is_safe_until_ninety_days_before_its_end_and_never_without_a_date(int major, string today, bool safe) =>
        Assert.Equal(safe, IsSafeOn(major, DateOnly.ParseExact(today, "yyyy-MM-dd")));

    private static bool IsSafeOn(int major, DateOnly today) =>
        EndOfSupport.TryGetValue(major, out var end) && today < end.AddDays(-DaysOfWarning);

    private static List<(string File, int Major)> Named()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Budgeting.sln"))) root = root.Parent;
        Assert.NotNull(root);

        var named = new List<(string, int)>();
        void Read(string path, string pattern)
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(path), pattern)) named.Add((Path.GetFileName(path), int.Parse(m.Groups[1].Value)));
        }
        foreach (var folder in new[] { "src", "tests" })
            foreach (var project in Directory.EnumerateDirectories(Path.Combine(root.FullName, folder)).SelectMany(d => Directory.EnumerateFiles(d, "*.csproj")))
                Read(project, @"<TargetFramework>net(\d+)\.");
        Read(Path.Combine(root.FullName, "Dockerfile"), @"mcr\.microsoft\.com/dotnet/[\w-]+:(\d+)\.");
        Read(Path.Combine(root.FullName, ".github", "workflows", "ci.yml"), @"dotnet-version: (\d+)\.");
        using var kit = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "global.json")));
        named.Add(("global.json", Version.Parse(kit.RootElement.GetProperty("sdk").GetProperty("version").GetString()!).Major));
        using var tools = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, ".config", "dotnet-tools.json")));
        named.Add(("dotnet-tools.json", Version.Parse(tools.RootElement.GetProperty("tools").GetProperty("dotnet-ef").GetProperty("version").GetString()!).Major));
        return named;
    }
}
