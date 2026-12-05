using Budgeting.Api.Tests.Logging;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// <c>DB_SNAPSHOT</c> (docs/SPEC.md 6.2) is read at every start, whatever the database: a value other than on or off stops
/// start-up with a fixed Error line naming the setting, written before the general start-up failure line, never the value.
/// </summary>
public class DatabaseSnapshotSettingTests
{
    [Theory]
    [InlineData("wombat")]
    [InlineData("false")]
    public void A_snapshot_setting_other_than_on_or_off_stops_start_up_with_a_fixed_line_naming_it(string value)
    {
        using var app = new LoggedApp(true, ("DB_SNAPSHOT", value));

        Assert.ThrowsAny<Exception>(() => app.Client());

        var errors = app.Logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.Equal("DB_SNAPSHOT must be on or off; start-up stopped", errors[^2].Text);
        Assert.StartsWith("Start-up failed.", errors[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(app.Logs.Records, r => r.Text.StartsWith("Database ready", StringComparison.Ordinal));
        Assert.DoesNotContain("wombat", app.Logs.Everything, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    public void On_or_off_starts(string value)
    {
        using var app = new LoggedApp(true, ("DB_SNAPSHOT", value));

        _ = app.Client();

        Assert.Single(app.Logs.Where("Database ready"));
    }
}
