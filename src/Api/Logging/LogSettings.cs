using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Logging;

/// <summary>
/// The two log settings (docs/SPEC.md 6.1). <c>LOG_LEVEL</c>: trace, debug, information (the default), warning or error.
/// <c>LOG_FORMAT</c>: text (the default) or json. Both are read from configuration when the first logger is made, so a
/// value supplied as <c>NAME_FILE</c> or by the test host is seen; <see cref="Check"/> refuses a bad value at start-up.
/// <para>
/// At information and above, every <c>Microsoft.*</c> and <c>System.*</c> category is held at Warning (Entity Framework
/// and data protection higher still: the request log reports a failed query, and the app reports where its keys are),
/// so the default output is the app's own lines. At debug the framework speaks at Information, SQL text included; at
/// trace, at Debug. Sensitive data logging is never turned on, so SQL parameters are never shown.
/// </para>
/// </summary>
public static class LogSettings
{
    public const string LevelKey = "LOG_LEVEL";
    public const string FormatKey = "LOG_FORMAT";

    private static readonly string[] FrameworkPrefixes = ["Microsoft", "System"];

    /// <summary>The level named by <paramref name="value"/>, Information when it is empty, null when it is anything else.</summary>
    public static LogLevel? ParseLevel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => LogLevel.Information,
        "trace" => LogLevel.Trace,
        "debug" => LogLevel.Debug,
        "information" => LogLevel.Information,
        "warning" => LogLevel.Warning,
        "error" => LogLevel.Error,
        _ => null,
    };

    /// <summary>The console formatter named by <paramref name="value"/>: text when empty, null when it is neither text nor json.</summary>
    public static string? ParseFormat(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "text" => TextLogFormatter.FormatterName,
        "json" => JsonLogFormatter.FormatterName,
        _ => null,
    };

    /// <summary>Replaces the default providers with the console, written by the app's own formatters.</summary>
    public static ILoggingBuilder AddAppLogging(this ILoggingBuilder logging)
    {
        logging.ClearProviders();
        logging.AddConsole();
        logging.AddConsoleFormatter<TextLogFormatter, ConsoleFormatterOptions>();
        logging.AddConsoleFormatter<JsonLogFormatter, ConsoleFormatterOptions>();
        logging.Services.TryAddSingleton(TimeProvider.System);
        logging.Services.AddSingleton<IConfigureOptions<LoggerFilterOptions>, ConfigureLevels>();
        logging.Services.AddSingleton<IConfigureOptions<ConsoleLoggerOptions>, ConfigureConsole>();
        return logging;
    }

    /// <summary>Stops start-up with a clear message when either setting has a value it does not know.</summary>
    public static void Check(IConfiguration configuration)
    {
        if (ParseLevel(configuration[LevelKey]) is null)
            throw new InvalidOperationException($"{LevelKey} must be one of trace, debug, information, warning or error.");
        if (ParseFormat(configuration[FormatKey]) is null)
            throw new InvalidOperationException($"{FormatKey} must be text or json.");
    }

    private sealed class ConfigureLevels(IConfiguration configuration) : IConfigureOptions<LoggerFilterOptions>
    {
        public void Configure(LoggerFilterOptions options)
        {
            // A bad value is refused by Check; until then it logs as the default.
            var level = ParseLevel(configuration[LevelKey]) ?? LogLevel.Information;
            options.MinLevel = level;
            var framework = level switch
            {
                LogLevel.Trace => LogLevel.Debug,
                LogLevel.Debug => LogLevel.Information,
                _ => (LogLevel)Math.Max((int)level, (int)LogLevel.Warning),
            };
            foreach (var prefix in FrameworkPrefixes) options.Rules.Add(new LoggerFilterRule(null, prefix, framework, null));
            // Its "Request starting" line carries the full address, query string included, at every level below Warning.
            options.Rules.Add(new LoggerFilterRule(null, "Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning, null));
            if (level >= LogLevel.Information)
            {
                options.Rules.Add(new LoggerFilterRule(null, "Microsoft.EntityFrameworkCore", LogLevel.Critical, null));
                options.Rules.Add(new LoggerFilterRule(null, "Microsoft.AspNetCore.DataProtection", LogLevel.Error, null));
            }
        }
    }

    private sealed class ConfigureConsole(IConfiguration configuration) : IConfigureOptions<ConsoleLoggerOptions>
    {
        public void Configure(ConsoleLoggerOptions options) =>
            options.FormatterName = ParseFormat(configuration[FormatKey]) ?? TextLogFormatter.FormatterName;
    }
}
