using Budgeting.Api.Logging;

namespace Budgeting.Api.Infrastructure;

/// <summary>Where <see cref="StdinStop"/> reads from: the process's standard input, or a pipe a test passes.</summary>
public sealed record StandardInput(Func<Stream> Open)
{
    public static StandardInput Console { get; } = new(System.Console.OpenStandardInput);
}

/// <summary>
/// <c>STOP_WHEN_STDIN_CLOSES</c> (docs/SPEC.md 4.34 and 6): <c>true</c> or <c>false</c> (the default), read with case and
/// spaces ignored. Anything else stops start-up with a fixed Error event naming the setting, never the value.
/// </summary>
public static class StdinStopSetting
{
    public const string Key = "STOP_WHEN_STDIN_CLOSES";

    /// <summary>The setting, or null for a value outside its words.</summary>
    public static bool? Parse(string? value) => string.IsNullOrWhiteSpace(value) ? false : value.Trim().ToLowerInvariant() switch
    {
        "true" => true,
        "false" => false,
        _ => null,
    };
}

/// <summary>
/// The Windows app holds the server's standard input open (docs/SPEC.md 4.34 "The server's environment"): when it closes
/// (Quit, or a tray that crashed or was killed) the server stops gracefully. Reads on the thread pool until end of stream,
/// then asks the host to stop. A stop for any other reason never waits for the read, which a console stream may not end.
/// </summary>
public sealed class StdinStop(StandardInput input, IHostApplicationLifetime lifetime, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>
    /// How long the host's stop may take while this is on (<c>HostOptions.ShutdownTimeout</c>, 30 seconds by default): within
    /// the 15 seconds the tray waits after closing standard input before it ends the server (<c>ServerStops.QuitWait</c>,
    /// pinned by Tray.Rules' <c>ServerStopsTests</c>), so the stop's checkpoint (<c>SqliteStop</c>) still runs.
    /// </summary>
    public static readonly TimeSpan ShutdownAllowance = TimeSpan.FromSeconds(10);

    private readonly ILogger _logger = loggers.CreateLogger<StdinStop>();

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // On the thread pool, never the context start-up came from, and queued before start-up returns.
        var reading = Task.Run(() => ReadToEndAsync(stoppingToken), CancellationToken.None);
        return WaitAsync(reading, stoppingToken);
    }

    private static async Task WaitAsync(Task reading, CancellationToken stoppingToken)
    {
        try
        {
            await reading.WaitAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping for another reason: the read is left to end with the process.
        }
    }

    private async Task ReadToEndAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var stream = input.Open();
            var buffer = new byte[256];
            while (await stream.ReadAsync(buffer, stoppingToken).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // A broken pipe is a closed one.
        }
        if (stoppingToken.IsCancellationRequested) return;
        AppEvents.StandardInputClosed(_logger);
        lifetime.StopApplication();
    }
}

/// <summary>Refuses a bad <c>STOP_WHEN_STDIN_CLOSES</c> when the host starts, before anything is served.</summary>
public sealed class StdinStopRefusal(ILoggerFactory loggers) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        AppEvents.StopWhenStdinClosesInvalid(loggers.CreateLogger(StartupSummary.Category));
        throw new InvalidOperationException(StdinStopSetting.Key + " has a value outside its listed words.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Registers <see cref="StdinStop"/> only when the setting is true; nothing reads standard input otherwise.</summary>
public sealed class StdinStopFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        switch (StdinStopSetting.Parse(configuration[StdinStopSetting.Key]))
        {
            case null:
                services.AddHostedService<StdinStopRefusal>();
                break;
            case true:
                services.AddSingleton(StandardInput.Console);
                services.AddHostedService<StdinStop>();
                services.Configure<HostOptions>(o => o.ShutdownTimeout = StdinStop.ShutdownAllowance);
                break;
        }
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }
}
