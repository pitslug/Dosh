using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Logging;

/// <summary>
/// The start-up line on Windows (docs/SPEC.md 4.34 "Logs"): a data directory or database file under <c>%LOCALAPPDATA%</c> is
/// written relative to it, so a pasted log does not carry the Windows account's name. Elsewhere the path is unchanged.
/// </summary>
public sealed class StartupPathTests
{
    private static HostPlatform Windows(string? localAppData) =>
        new(IsWindows: true, Variable: name => name == "LOCALAPPDATA" ? localAppData : null);

    [Theory]
    [InlineData(@"C:\Users\Someone\AppData\Local\HouseholdBudgetData\config", @"%LOCALAPPDATA%\HouseholdBudgetData\config")]
    [InlineData(@"c:\users\someone\appdata\local\HouseholdBudgetData\budget.db", @"%LOCALAPPDATA%\HouseholdBudgetData\budget.db")]
    [InlineData(@"C:\Users\Someone\AppData\Local", @"%LOCALAPPDATA%")]
    [InlineData(@"C:\Users\Someone\AppData\Local\", @"%LOCALAPPDATA%\")]
    [InlineData(@"C:\Users\Someone\AppData\Local/HouseholdBudgetData", @"%LOCALAPPDATA%/HouseholdBudgetData")]
    public void On_Windows_a_path_under_LOCALAPPDATA_is_written_relative_to_it(string path, string written) =>
        Assert.Equal(written, StartupSummary.PathForLog(path, Windows(@"C:\Users\Someone\AppData\Local")));

    [Fact]
    public void A_LOCALAPPDATA_ending_in_a_separator_is_matched_the_same() =>
        Assert.Equal(@"%LOCALAPPDATA%\HouseholdBudgetData", StartupSummary.PathForLog(@"C:\Users\Someone\AppData\Local\HouseholdBudgetData", Windows(@"C:\Users\Someone\AppData\Local\")));

    [Theory]
    [InlineData(@"C:\Users\Someone\AppData\LocalLow\Data")] // a sibling that starts with the same letters
    [InlineData(@"D:\Budget\config")]
    [InlineData(@"config")]
    public void On_Windows_a_path_elsewhere_is_unchanged(string path) =>
        Assert.Equal(path, StartupSummary.PathForLog(path, Windows(@"C:\Users\Someone\AppData\Local")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void On_Windows_with_no_LOCALAPPDATA_the_path_is_unchanged(string? localAppData) =>
        Assert.Equal(@"C:\Users\Someone\AppData\Local\Data", StartupSummary.PathForLog(@"C:\Users\Someone\AppData\Local\Data", Windows(localAppData)));

    [Fact]
    public void Elsewhere_the_path_is_unchanged_even_under_a_LOCALAPPDATA()
    {
        var notWindows = new HostPlatform(IsWindows: false, Variable: _ => "/home/someone/.local");
        Assert.Equal("/home/someone/.local/data", StartupSummary.PathForLog("/home/someone/.local/data", notWindows));
    }

    [Fact]
    public void The_start_up_line_writes_the_data_directory_relative_to_LOCALAPPDATA_on_Windows()
    {
        var root = Path.Combine(Path.GetTempPath(), "someone-" + Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "HouseholdBudgetData", "config");
        var logs = new RecordingLogs();
        using var host = new TestHost { Settings = { ["DATA_DIR"] = dataDir } };
        using var app = host.WithWebHostBuilder(b => b
            .ConfigureLogging(l => l.AddProvider(logs))
            .ConfigureTestServices(s => s.AddSingleton(Windows(root))));
        _ = app.CreateClient();

        var data = Assert.Single(logs.Where("Data directory"));
        var written = (string?)data["DataDir"];
        Assert.Equal("%LOCALAPPDATA%" + Path.DirectorySeparatorChar + Path.Combine("HouseholdBudgetData", "config"), written);
        Assert.DoesNotContain(root, logs.Everything, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_start_up_line_writes_the_data_directory_as_set_where_not_on_Windows()
    {
        var root = Path.Combine(Path.GetTempPath(), "someone-" + Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(root, "HouseholdBudgetData", "config");
        var logs = new RecordingLogs();
        using var host = new TestHost { Settings = { ["DATA_DIR"] = dataDir } };
        using var app = host.WithWebHostBuilder(b => b
            .ConfigureLogging(l => l.AddProvider(logs))
            .ConfigureTestServices(s => s.AddSingleton(new HostPlatform(IsWindows: false, Variable: _ => root))));
        _ = app.CreateClient();

        Assert.Equal(dataDir, (string?)Assert.Single(logs.Where("Data directory"))["DataDir"]);
    }
}
