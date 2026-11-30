using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Logging;

/// <summary>
/// The two log settings (docs/SPEC.md 6.1). <c>LOG_LEVEL</c>: trace, debug, information (the default), warning or error.
/// <c>LOG_FORMAT</c>: text (the default) or json. Both are read from configuration when the first logger is made, so a
/// value supplied as <c>NAME_FILE</c> or by the test host is seen; <see cref="Check"/> refuses a bad value at start-up.
/// They are the only way to change what is logged: the framework's own <c>Logging</c> configuration section is not read.
/// <para>
/// Every <c>Microsoft.*</c>, <c>System.*</c> and <c>Npgsql*</c> category is held at Warning at every level (Entity Framework
/// at Critical: the request log reports a failed query). At debug and trace only <see cref="OpenAtDebug"/> opens below
/// that, at Information and Debug: framework categories below Warning can quote a query string, a header or a request
/// line, so each one opened is named and checked. Sensitive data logging is never turned on, so SQL parameters are never shown.
/// </para>
/// </summary>
public static class LogSettings
{
    public const string LevelKey = "LOG_LEVEL";
    public const string FormatKey = "LOG_FORMAT";

    private static readonly string[] FrameworkPrefixes = ["Microsoft", "System", "Npgsql"];

    /// <summary>
    /// The only framework categories that open below Warning, at debug and trace: SQL text and migrations, the session
    /// cookie handler, the key ring, and the host's start and stop.
    /// </summary>
    public static readonly IReadOnlyList<string> OpenAtDebug =
    [
        "Microsoft.EntityFrameworkCore.Database.Command",
        "Microsoft.EntityFrameworkCore.Migrations",
        "Microsoft.AspNetCore.Authentication.Cookies",
        "Microsoft.AspNetCore.DataProtection",
        "Microsoft.Hosting.Lifetime",
    ];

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

    /// <summary>
    /// Replaces the default providers with the console, written by the app's own formatters, and drops the filter rules
    /// the host read from the <c>Logging</c> configuration section. Call it straight after creating the builder.
    /// </summary>
    public static ILoggingBuilder AddAppLogging(this ILoggingBuilder logging)
    {
        // The host binds the Logging section through one options class (internal to the framework, so found by name);
        // the framework's default level stays, or a later AddLogging call would add it again after the app's rules.
        foreach (var bound in logging.Services.Where(d => d.ServiceType == typeof(IConfigureOptions<LoggerFilterOptions>)
                     && (d.ImplementationType ?? d.ImplementationInstance?.GetType())?.Name == "LoggerFilterConfigureOptions").ToList())
            logging.Services.Remove(bound);
        logging.Services.RemoveAll<IOptionsChangeTokenSource<LoggerFilterOptions>>();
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
            var closed = (LogLevel)Math.Max((int)level, (int)LogLevel.Warning);
            foreach (var prefix in FrameworkPrefixes) options.Rules.Add(new LoggerFilterRule(null, prefix, closed, null));
            options.Rules.Add(new LoggerFilterRule(null, "Microsoft.EntityFrameworkCore", LogLevel.Critical, null));

            if (level >= LogLevel.Information)
            {
                // The app reports where its keys are kept; the key ring's own warnings repeat it on every start.
                options.Rules.Add(new LoggerFilterRule(null, "Microsoft.AspNetCore.DataProtection", LogLevel.Error, null));
                return;
            }
            var open = level == LogLevel.Trace ? LogLevel.Debug : LogLevel.Information;
            foreach (var category in OpenAtDebug) options.Rules.Add(new LoggerFilterRule(null, category, open, null));
        }
    }

    private sealed class ConfigureConsole(IConfiguration configuration) : IConfigureOptions<ConsoleLoggerOptions>
    {
        public void Configure(ConsoleLoggerOptions options) =>
            options.FormatterName = ParseFormat(configuration[FormatKey]) ?? TextLogFormatter.FormatterName;
    }
}
