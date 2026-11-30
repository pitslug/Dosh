using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.Extensions.DependencyInjection;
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

    private static bool Enabled(LoggedApp app, string category, LogLevel level) =>
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category).IsEnabled(level);

    [Theory]
    [InlineData("debug")]
    [InlineData("trace")]
    public void At_debug_and_trace_only_the_named_framework_categories_open_below_warning(string level)
    {
        using var app = new LoggedApp(true, ("LOG_LEVEL", level));
        _ = app.Client();
        var open = level == "trace" ? LogLevel.Debug : LogLevel.Information;

        foreach (var category in new[] { "Microsoft.EntityFrameworkCore.Database.Command", "Microsoft.EntityFrameworkCore.Migrations",
                     "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler", "Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager",
                     "Microsoft.Hosting.Lifetime" })
            Assert.True(Enabled(app, category, open), category);

        foreach (var category in new[] { "Microsoft.AspNetCore.Http.RequestDelegateFactory", "Microsoft.AspNetCore.Server.Kestrel.BadRequests",
                     "Microsoft.AspNetCore.Hosting.Diagnostics", "Microsoft.AspNetCore.Routing.EndpointMiddleware", "Microsoft.EntityFrameworkCore.Update",
                     "System.Net.Http.HttpClient.Default.LogicalHandler", "Npgsql.Connection", "Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectHandler" })
            Assert.False(Enabled(app, category, LogLevel.Information), category);
        Assert.True(Enabled(app, "Budgeting.Api.Anything", level == "trace" ? LogLevel.Trace : LogLevel.Debug));
    }

    [Fact]
    public async Task At_trace_a_query_value_that_will_not_bind_never_reaches_the_log()
    {
        using var app = new LoggedApp(true, ("LOG_LEVEL", "trace"));
        var api = new TestApi(app.Client());
        var category = await api.Spending();

        var response = await api.GetResponse($"/api/categories/{category}/transactions?limit=secret-query-value");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("secret-query-value", app.Logs.Everything, StringComparison.Ordinal);
        Assert.Contains(app.Logs.Records, r => r.Level == LogLevel.Debug && r.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)); // trace really is on
    }

    [Fact]
    public void The_standard_logging_section_changes_nothing()
    {
        using var app = new LoggedApp(true,
            ("Logging:LogLevel:Default", "Trace"),
            ("Logging:LogLevel:Microsoft", "Trace"),
            ("Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics", "Trace"),
            ("Logging:LogLevel:Microsoft.AspNetCore.Authentication.OpenIdConnect", "Trace"),
            ("Logging:Console:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics", "Trace"),
            ("Logging:Console:LogLevel:Microsoft.AspNetCore.Authentication.OpenIdConnect", "Trace"),
            ("Logging:Console:FormatterName", "json"));
        _ = app.Client();

        Assert.False(Enabled(app, "Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Information));
        Assert.False(Enabled(app, "Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectHandler", LogLevel.Critical));
        Assert.False(Enabled(app, "Microsoft.AspNetCore.Routing.EndpointMiddleware", LogLevel.Information));
        Assert.False(Enabled(app, "Budgeting.Api.Anything", LogLevel.Debug));
        Assert.Equal(TextLogFormatter.FormatterName, ConsoleFormatterName(app));
    }

    private static string? ConsoleFormatterName(LoggedApp app) =>
        app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>>().CurrentValue.FormatterName;

    [Theory]
    [InlineData(null, TextLogFormatter.FormatterName, typeof(TextLogFormatter))]
    [InlineData("json", JsonLogFormatter.FormatterName, typeof(JsonLogFormatter))]
    public void The_console_always_writes_through_the_apps_own_formatter(string? format, string name, Type type)
    {
        Assert.Equal(("app-text", "app-json"), (TextLogFormatter.FormatterName, JsonLogFormatter.FormatterName));
        using var app = format is null ? new LoggedApp() : new LoggedApp(true, ("LOG_FORMAT", format));
        _ = app.Client();

        Assert.Equal(name, ConsoleFormatterName(app));
        var formatter = Assert.Single(app.Services.GetServices<Microsoft.Extensions.Logging.Console.ConsoleFormatter>(), f => f.Name == name);
        Assert.IsType(type, formatter);
    }

    [Theory]
    [InlineData("debug", true)]
    [InlineData("loud", false)]
    public void Log_level_can_be_given_as_a_file(string content, bool accepted)
    {
        var file = Path.Combine(Path.GetTempPath(), "log-level-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, content + "\n");
        try
        {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddSecretFiles(new System.Collections.Hashtable { ["LOG_LEVEL_FILE"] = file })
                .Build();

            Assert.Equal(content, configuration["LOG_LEVEL"]);
            if (accepted) Assert.Equal(LogLevel.Debug, LogSettings.ParseLevel(configuration["LOG_LEVEL"]));
            else Assert.Throws<InvalidOperationException>(() => LogSettings.Check(configuration));
        }
        finally
        {
            File.Delete(file);
        }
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
