using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Data;

/// <summary>
/// The clean stop on sqlite (docs/SPEC.md 4.33, "A clean stop, and replacing the file"): when the host has stopped, the
/// database is checkpointed and every pooled connection closed (<see cref="SqliteFile.CheckpointAndRelease"/>), so after
/// Quit the <c>-wal</c> is empty. It hangs off <see cref="IHostApplicationLifetime.ApplicationStopped"/>, raised after every
/// hosted service has stopped: features register in name order and the host stops their services in reverse, so a service
/// of a feature named before this one (the bank feed schedule) stops, and may still write, after this one's own
/// <c>StopAsync</c>. Nothing for an in-memory data source.
/// </summary>
internal sealed class SqliteStop(IHostApplicationLifetime lifetime, IServiceProvider services, ILoggerFactory loggers) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        string? connectionString;
        using (var scope = services.CreateScope())
            connectionString = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetConnectionString();
        if (connectionString is null || SqliteFile.IsInMemory(connectionString)) return Task.CompletedTask;

        var logger = loggers.CreateLogger<SqliteStop>();
        lifetime.ApplicationStopped.Register(() =>
        {
            try
            {
                if (!SqliteFile.CheckpointAndRelease(connectionString)) AppEvents.SqliteStopCheckpointBusy(logger);
            }
            catch (Exception ex)
            {
                AppEvents.SqliteStopCheckpointFailed(logger, ex.GetType().Name);
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Registers <see cref="SqliteStop"/> on sqlite, and the file's lock start-up takes (<see cref="SqliteServerLock"/>); Postgres
/// needs neither.
/// </summary>
public sealed class SqliteStopFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Always there, so start-up finds it whatever decided the provider; it holds nothing until start-up takes it.
        services.AddSingleton<SqliteServerLock>();
        if (DatabaseSetup.IsSqlite(configuration)) services.AddHostedService<SqliteStop>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }
}
