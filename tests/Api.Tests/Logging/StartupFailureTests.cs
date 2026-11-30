using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Logging;

/// <summary>
/// A start-up that cannot reach or migrate the database (docs/SPEC.md 6.1) writes one line in the app's format with a fixed
/// hint, the exception's type and stack, and never its message, which can name the database user.
/// </summary>
public class StartupFailureTests
{
    private sealed class RefuseEveryCommand : DbCommandInterceptor
    {
        private static Exception Refusal() => new InvalidOperationException("28P01: password authentication failed for user \"wombatuser\"");

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) => throw Refusal();
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => throw Refusal();
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) => throw Refusal();
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) => throw Refusal();
        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) => throw Refusal();
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) => throw Refusal();
    }

    [Fact]
    public void A_database_that_cannot_be_used_at_start_up_is_one_error_line_with_a_hint_and_no_message_or_user()
    {
        using var app = new LoggedApp(true, ("DB_USER", "wombatuser"));
        app.Host.Interceptors.Add(new RefuseEveryCommand());

        Assert.ThrowsAny<Exception>(() => app.Client());

        var failed = Assert.Single(app.Logs.Records, r => r.Level >= LogLevel.Error);
        Assert.Equal("Budgeting.Api.Startup", failed.Category);
        Assert.StartsWith("Start-up failed. The database could not be reached or a migration failed.", failed.Text, StringComparison.Ordinal);
        Assert.Contains("    System.InvalidOperationException", failed.Formatted, StringComparison.Ordinal);
        // The exception object itself carries the message to every provider; what matters is what the console writes.
        Assert.IsType<InvalidOperationException>(failed.Exception);
        var written = string.Join("\n", app.Logs.Records.Select(r => r.Formatted + "\n" + r.Json));
        Assert.DoesNotContain("wombat", written, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password authentication", written, StringComparison.Ordinal);
        Assert.DoesNotContain(app.Logs.Records, r => r.Text.StartsWith("Started", StringComparison.Ordinal));
    }

    private sealed class ThrowsAtStart : Microsoft.Extensions.Hosting.IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("address already in use by wombatservice");
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void A_host_that_cannot_start_is_one_error_line_written_while_the_log_still_works()
    {
        using var host = new TestHost { UseTestAuth = true };
        var logs = new RecordingLogs();
        using var factory = host.WithWebHostBuilder(b =>
        {
            b.ConfigureLogging(l => l.AddProvider(logs));
            b.ConfigureServices(s => Microsoft.Extensions.DependencyInjection.ServiceCollectionHostedServiceExtensions.AddHostedService<ThrowsAtStart>(s));
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        // The host writes its own error line too, in the same format; the app's line is the one that carries the hint.
        var failed = Assert.Single(logs.Records, r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup");
        Assert.StartsWith("The app stopped with an error.", failed.Text, StringComparison.Ordinal);
        Assert.Contains("    System.InvalidOperationException", failed.Formatted, StringComparison.Ordinal);
        var written = string.Join("\n", logs.Records.Select(r => r.Formatted + "\n" + r.Json));
        Assert.DoesNotContain("wombat", written, StringComparison.OrdinalIgnoreCase);
    }
}
