using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Logging;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Logging;

/// <summary><c>LOG_LEVEL</c> and <c>LOG_FORMAT</c> (docs/SPEC.md 6.1), and how quiet the framework is by default.</summary>
public class LogSettingsTests
{
    [Theory]
    [InlineData(null, LogLevel.Information)]
    [InlineData("", LogLevel.Information)]
    [InlineData("trace", LogLevel.Trace)]
    [InlineData("Debug", LogLevel.Debug)]
    [InlineData(" information ", LogLevel.Information)]
    [InlineData("WARNING", LogLevel.Warning)]
    [InlineData("error", LogLevel.Error)]
    public void Log_level_accepts_the_five_names_in_any_case(string? value, LogLevel expected) =>
        Assert.Equal(expected, LogSettings.ParseLevel(value));

    [Theory]
    [InlineData("loud")]
    [InlineData("info")]
    [InlineData("critical")]
    [InlineData("none")]
    public void Any_other_log_level_is_refused(string value) =>
        Assert.Null(LogSettings.ParseLevel(value));

    [Theory]
    [InlineData("LOG_LEVEL", "loud")]
    [InlineData("LOG_FORMAT", "xml")]
    public void A_bad_log_setting_stops_start_up_with_a_message_naming_it(string key, string value)
    {
        using var app = new LoggedApp(true, (key, value));
        var thrown = Assert.ThrowsAny<Exception>(() => app.Client());
        var problem = thrown as InvalidOperationException ?? thrown.InnerException as InvalidOperationException;
        Assert.NotNull(problem);
        Assert.Contains(key, problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Log_format_is_text_unless_it_says_json() =>
        Assert.Equal((TextLogFormatter.FormatterName, TextLogFormatter.FormatterName, JsonLogFormatter.FormatterName, (string?)null),
            (LogSettings.ParseFormat(null), LogSettings.ParseFormat("Text"), LogSettings.ParseFormat("json"), LogSettings.ParseFormat("xml")));

    [Fact]
    public async Task At_the_default_level_a_request_that_reads_and_writes_the_database_logs_nothing_from_the_framework()
    {
        using var app = new LoggedApp();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount("Framework quiet account");
        await api.Account(account);

        Assert.Contains(app.Logs.Records, r => r.Category.StartsWith("Budgeting.", StringComparison.Ordinal)); // the capture works
        var framework = app.Logs.Records.Where(r => r.Category.StartsWith("Microsoft.", StringComparison.Ordinal) || r.Category.StartsWith("System.", StringComparison.Ordinal)).ToList();
        Assert.True(framework.Count == 0, string.Join("\n", framework.Select(r => r.Formatted)));
        Assert.DoesNotContain(app.Logs.Records, r => r.Level < LogLevel.Information);
    }

    [Fact]
    public async Task At_debug_the_framework_speaks_at_information_and_sql_text_is_visible()
    {
        using var app = new LoggedApp(true, ("LOG_LEVEL", "debug"));
        var api = new TestApi(app.Client());
        await api.CreateAccount("Framework debug account");

        Assert.Contains(app.Logs.Records, r => r.Category == "Microsoft.EntityFrameworkCore.Database.Command" && r.Text.Contains("INSERT", StringComparison.Ordinal));
        Assert.DoesNotContain(app.Logs.Records, r => r.Category.StartsWith("Microsoft.", StringComparison.Ordinal) && r.Level < LogLevel.Information);
    }

    [Fact]
    public void Nothing_in_the_api_turns_on_sensitive_data_logging_or_detailed_errors()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var root = Path.Combine(dir!.FullName, "src", "Api");
        var found = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f) is var text && (text.Contains("EnableSensitiveDataLogging", StringComparison.Ordinal) || text.Contains("EnableDetailedErrors", StringComparison.Ordinal)))
            .ToList();
        Assert.True(found.Count == 0, string.Join(", ", found));
    }
}
