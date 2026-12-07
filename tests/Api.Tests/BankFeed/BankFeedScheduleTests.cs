using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The schedule (docs/SPEC.md 4.18 "Pulling"): first run five minutes after start, then every four hours, on the injected
/// clock; every budget pulled inside its own budget. The test host never runs the schedule itself, so each test starts one
/// by hand on a clock it moves. All values are synthetic.
/// </summary>
public class BankFeedScheduleTests
{
    [Fact]
    public void The_app_runs_the_schedule_as_a_hosted_service()
    {
        var feature = new BankFeedFeature();
        var services = new ServiceCollection();
        feature.AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(BankFeedSchedule));
    }

    [Fact]
    public async Task No_run_before_five_minutes_one_after_and_the_next_four_hours_later_with_each_budget_pulled_in_its_own()
    {
        await using var app = BankFeedApp.Start();
        var other = await BudgetKit.CreateBudgetAsync(app.Client(), BudgetKit.Name("Second"));
        var here = await PullKit.AccountAsync(app);
        var there = await PullKit.AccountAsync(app, other);
        var first = await PullKit.SeedConnectionAsync(app);
        var second = await PullKit.SeedConnectionAsync(app, budgetId: other, grant: "11111111-2222-4333-8444-555555555555");
        await PullKit.LinkAsync(app, first, here, "acct-here");
        await PullKit.LinkAsync(app, second, there, "acct-there", budgetId: other);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1")]);
        var clock = new TimerClock(DateTimeOffset.UtcNow);
        var schedule = ActivatorUtilities.CreateInstance<BankFeedSchedule>(app.Factory.Services, (TimeProvider)clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await schedule.StartAsync(CancellationToken.None);
        try
        {
            clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
            Assert.Empty(app.Openfeed.Requests);

            clock.Advance(TimeSpan.FromSeconds(1));
            await schedule.WaitForRunAsync(timeout.Token);
            Assert.Equal(2, PullKit.Refreshes(app));
            Assert.Single(await PullKit.RowsAsync(app, here));
            Assert.Single(await PullKit.RowsAsync(app, there));
            Assert.All(await PullKit.RowsAsync(app, there), r => Assert.Equal(other, r.BudgetId));

            clock.Advance(TimeSpan.FromHours(4) - TimeSpan.FromSeconds(1));
            Assert.Equal(2, PullKit.Refreshes(app));

            clock.Advance(TimeSpan.FromSeconds(1));
            await schedule.WaitForRunAsync(timeout.Token);
            Assert.Equal(4, PullKit.Refreshes(app));
        }
        finally
        {
            await schedule.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_run_never_waits_for_the_synchronisation_context_the_schedule_was_started_on()
    {
        // On Postgres a test host's start blocks xUnit's few threads while it copies the template database, so a run whose
        // continuations go back to the starting thread's context can wait minutes (CI, 8 December 2026). A context that
        // never runs what is posted to it makes that wait permanent, on sqlite too.
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, "acct-context");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1")]);
        var clock = new TimerClock(DateTimeOffset.UtcNow);
        var schedule = ActivatorUtilities.CreateInstance<BankFeedSchedule>(app.Factory.Services, (TimeProvider)clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var original = SynchronizationContext.Current;
        Task started;
        SynchronizationContext.SetSynchronizationContext(new NeverRunsContext());
        try
        {
            started = schedule.StartAsync(CancellationToken.None);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
        try
        {
            await started;
            // Moved from another context, so anything the schedule left to resume on the dead one is posted there, not
            // run inline by this thread.
            clock.Advance(BankFeedSchedule.FirstRunAfter);
            await schedule.WaitForRunAsync(timeout.Token);
            Assert.Single(await PullKit.RowsAsync(app, account));
        }
        finally
        {
            // A run stuck on the dead context never ends, so the stop gives up after a while rather than hang the suite.
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await schedule.StopAsync(stop.Token);
        }
    }

    [Fact]
    public async Task A_failing_connection_is_logged_by_type_name_and_never_stops_the_others()
    {
        await using var app = BankFeedApp.Start();
        var broken = await PullKit.AccountAsync(app);
        var fine = await PullKit.AccountAsync(app);
        var bad = await PullKit.SeedConnectionAsync(app, grant: "11111111-2222-4333-8444-555555555555");
        var good = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, bad, broken, "acct-broken");
        await PullKit.LinkAsync(app, good, fine, "acct-fine");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1")]);
        app.Openfeed.Intercept = uri => uri.AbsolutePath == PullKit.DataPath("acct-broken", "transactions")
            ? throw new InvalidOperationException("Synthetic failure with a secret-looking message.")
            : null;
        var clock = new TimerClock(DateTimeOffset.UtcNow);
        var schedule = ActivatorUtilities.CreateInstance<BankFeedSchedule>(app.Factory.Services, (TimeProvider)clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await schedule.StartAsync(CancellationToken.None);
        try
        {
            clock.Advance(BankFeedSchedule.FirstRunAfter);
            await schedule.WaitForRunAsync(timeout.Token);
        }
        finally
        {
            await schedule.StopAsync(CancellationToken.None);
        }

        Assert.Single(await PullKit.RowsAsync(app, fine));
        Assert.Contains("InvalidOperationException", app.Logs.All);
        Assert.Contains(bad.ToString(), app.Logs.All);
        Assert.DoesNotContain("secret-looking", app.Logs.All);
    }
}

/// <summary>A synchronisation context that drops everything posted to it: work that returns to it never runs.</summary>
internal sealed class NeverRunsContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) { }
}

/// <summary>A clock that moves only when told, and fires the timers it made (one-shot or periodic) when their time comes.</summary>
internal sealed class TimerClock(DateTimeOffset start) : TimeProvider
{
    private readonly object _lock = new();
    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock) return _now;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        List<Timer> due;
        lock (_lock)
        {
            _now += by;
            due = _timers.Where(t => t.Due is { } at && at <= _now).ToList();
            foreach (var t in due) t.Due = t.Period is { } p ? _now + p : null;
        }
        foreach (var t in due) t.Fire();
    }

    private sealed class Timer(TimerClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due { get; set; }
        public TimeSpan? Period { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._lock)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                Period = period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero ? null : period;
                if (!clock._timers.Contains(this)) clock._timers.Add(this);
            }
            return true;
        }

        public void Dispose()
        {
            lock (clock._lock) clock._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
