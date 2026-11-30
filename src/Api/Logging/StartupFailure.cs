namespace Budgeting.Api.Logging;

/// <summary>
/// A start-up that fails (docs/SPEC.md 6.1): one error line in the app's own format with a fixed hint and the exception's
/// type and stack, then a non-zero exit. Left to the runtime, the crash would print the exception's message, which for a
/// database can name the user and host.
/// </summary>
public static partial class StartupFailure
{
    public enum Stage
    {
        /// <summary>Reaching or migrating the database.</summary>
        Database,

        /// <summary>Starting or running the host.</summary>
        Run,
    }

    /// <summary>False for the host's own signal that a design-time tool stopped it on purpose.</summary>
    public static bool IsReportable(Exception ex) => ex is not Microsoft.Extensions.Hosting.HostAbortedException;

    /// <summary>Writes the line, flushes the log by disposing the app, and returns the exit code.</summary>
    public static async Task<int> ReportAsync(WebApplication app, Exception ex, Stage stage)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(StartupSummary.Category);
        if (stage == Stage.Database) DatabaseFailed(logger, ex);
        else RunFailed(logger, ex);
        try
        {
            await app.DisposeAsync();
        }
        catch (Exception disposing)
        {
            // Nothing more can be done; the line above is what matters.
            _ = disposing;
        }
        return 1;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Start-up failed. The database could not be reached or a migration failed.")]
    private static partial void DatabaseFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The app stopped with an error. It could not start or could not keep running.")]
    private static partial void RunFailed(ILogger logger, Exception exception);
}
