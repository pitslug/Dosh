using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Runs the pull (docs/SPEC.md 4.18 "Pulling") <see cref="FirstRunAfter"/> after start-up and every <see cref="Every"/>
/// after each run ends, on the injected <see cref="TimeProvider"/>. Each budget's connections are listed in a scope of its
/// own with the current budget set, and each connection is pulled in a fresh scope of its own under that budget, so nothing
/// crosses budgets and one connection's failure (logged by the exception's type name) never stops the others. A run never
/// throws: a failure the host would see would stop it.
/// </summary>
public sealed class BankFeedSchedule(IServiceScopeFactory scopes, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    public static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Every = TimeSpan.FromHours(4);

    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.BankFeedCategory);
    private readonly SemaphoreSlim _ran = new(0);
    private Task _first = Task.CompletedTask;

    /// <summary>For tests: completes once per finished run, after the wait for the next one has begun.</summary>
    internal Task WaitForRunAsync(CancellationToken ct) => _ran.WaitAsync(ct);

    /// <summary>
    /// The first wait starts here, before start-up returns, so it counts from start-up: the framework runs all of
    /// <see cref="ExecuteAsync"/> on the thread pool, at some moment after that.
    /// </summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _first = Task.Delay(FirstRunAfter, time, CancellationToken.None);
        return base.StartAsync(cancellationToken);
    }

    // Task.Run as well as the framework's own: the loop never runs on the starting thread's synchronisation context, where
    // work posted back to a busy one can wait for minutes (the test host's on Postgres, 8 December 2026).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Run(() => LoopAsync(_first.WaitAsync(stoppingToken), stoppingToken), CancellationToken.None);

    private async Task LoopAsync(Task first, CancellationToken stoppingToken)
    {
        var wait = first;
        while (true)
        {
            try
            {
                await wait;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await RunOnceAsync(stoppingToken);
            wait = Task.Delay(Every, time, stoppingToken);
            _ran.Release();
        }
    }

    /// <summary>One run over every connection in every budget.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        List<Guid> budgets;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            budgets = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<BudgetRow>().Select(b => b.Id).ToListAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            AppEvents.BankFeedBudgetPullFailed(_logger, Guid.Empty, e.GetType().Name);
            return;
        }

        var pulled = 0;
        foreach (var budgetId in budgets)
        {
            if (ct.IsCancellationRequested) return;
            List<Guid> connections;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId);
                connections = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<BankConnection>().Select(c => c.Id).ToListAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                AppEvents.BankFeedBudgetPullFailed(_logger, budgetId, e.GetType().Name);
                continue;
            }

            foreach (var connectionId in connections)
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId);
                    await scope.ServiceProvider.GetRequiredService<BankFeedPuller>().PullConnectionAsync(connectionId, ct);
                    pulled++;
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    AppEvents.BankFeedPullFailed(_logger, connectionId, e.GetType().Name);
                }
            }
        }
        AppEvents.BankFeedRunFinished(_logger, budgets.Count, pulled);
    }
}
