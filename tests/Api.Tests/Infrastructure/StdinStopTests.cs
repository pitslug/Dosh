using System.IO.Pipes;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// <c>STOP_WHEN_STDIN_CLOSES</c> (docs/SPEC.md 4.34 and 6): the Windows app holds the server's standard input open, and the
/// server stops gracefully when it closes. Off by default; any value but true or false stops start-up. On a sqlite file the
/// stop is the clean stop of docs/SPEC.md 4.33: the <c>-wal</c> is empty afterwards.
/// </summary>
public sealed class StdinStopTests
{
    /// <summary>A real OS pipe, as the tray gives the server: the test holds the writing end.</summary>
    private sealed class Pipe : IDisposable
    {
        public AnonymousPipeServerStream Writer { get; } = new(PipeDirection.Out);
        public AnonymousPipeClientStream Reader { get; }
        public Pipe() => Reader = new AnonymousPipeClientStream(PipeDirection.In, Writer.ClientSafePipeHandle);
        public void Dispose()
        {
            Writer.Dispose();
            Reader.Dispose();
        }
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(TestHost host, StandardInput input) =>
        host.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(input)));

    private static Task Stopping(IServiceProvider services)
    {
        var stopping = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stopping.Register(() => done.TrySetResult());
        return done.Task;
    }

    [Fact]
    public async Task With_the_setting_on_the_host_stops_when_the_writer_of_its_standard_input_is_disposed()
    {
        using var pipe = new Pipe();
        using var host = new TestHost { Settings = { ["STOP_WHEN_STDIN_CLOSES"] = "true" } };
        using var app = Host(host, new StandardInput(() => pipe.Reader));
        _ = app.CreateClient();
        var stopping = Stopping(app.Services);

        pipe.Writer.WriteByte(42); // something read is not the end
        pipe.Writer.Flush();
        await Task.Delay(200);
        Assert.False(stopping.IsCompleted);
        Assert.Contains(app.Services.GetServices<IHostedService>(), s => s is StdinStop);

        pipe.Writer.Dispose();

        await stopping.WaitAsync(TimeSpan.FromSeconds(30)); // the test's own wait, not a timeout in the app
    }

    [Fact]
    public void With_the_setting_on_the_hosts_stop_takes_at_most_its_allowance_and_otherwise_the_default()
    {
        using var pipe = new Pipe();
        using var on = new TestHost { Settings = { ["STOP_WHEN_STDIN_CLOSES"] = "true" } };
        using var app = Host(on, new StandardInput(() => pipe.Reader));
        Assert.Equal(StdinStop.ShutdownAllowance, app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HostOptions>>().Value.ShutdownTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), StdinStop.ShutdownAllowance);

        using var off = new TestHost();
        Assert.Equal(TimeSpan.FromSeconds(30), off.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HostOptions>>().Value.ShutdownTimeout);
    }

    [Fact]
    public async Task On_a_sqlite_file_the_stop_when_standard_input_closes_leaves_the_wal_empty()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stdin-{Guid.NewGuid():N}.db");
        try
        {
            using var pipe = new Pipe();
            using var host = TestHost.OnSqliteFile(path);
            host.Settings["STOP_WHEN_STDIN_CLOSES"] = "true";
            // Pooled, as the app's connections are: an open pooled connection keeps the -wal unless the stop clears it.
            host.Settings["DB_SQLITE"] = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path }.ConnectionString;
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var app = host.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            {
                s.AddSingleton(new StandardInput(() => pipe.Reader));
                // Started first, so its stopped callback runs last (they run in reverse order), after the stop's checkpoint.
                s.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => new WhenStopped(sp.GetRequiredService<IHostApplicationLifetime>(), stopped)));
            }));
            var api = new TestApi(app.CreateClient());
            // The test's own idle connection holds the file open across the stop, so only a checkpoint can empty the -wal
            // (a last connection closing, or another test clearing every pool, would remove it).
            await using var watcher = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
            await watcher.OpenAsync();
            await using (var open = watcher.CreateCommand())
            {
                open.CommandText = "SELECT count(*) FROM sqlite_master";
                await open.ExecuteScalarAsync();
            }
            await api.CreateAccount("Everyday " + Guid.NewGuid().ToString("N")[..6]);
            Assert.True(new FileInfo(path + "-wal").Length > 0, "the test needs a -wal holding pages before the stop");

            pipe.Writer.Dispose();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the test's own wait, not a timeout in the app

            var wal = new FileInfo(path + "-wal");
            Assert.True(!wal.Exists || wal.Length == 0, $"The -wal holds {(wal.Exists ? wal.Length : 0)} bytes after the stop.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" }) File.Delete(file);
        }
    }

    private sealed class WhenStopped(IHostApplicationLifetime lifetime, TaskCompletionSource stopped) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lifetime.ApplicationStopped.Register(() => stopped.TrySetResult());
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData(" FALSE ")]
    public void With_the_setting_off_or_unset_nothing_reads_standard_input(string? value)
    {
        var opened = 0;
        using var host = new TestHost();
        if (value is not null) host.Settings["STOP_WHEN_STDIN_CLOSES"] = value;
        using var app = Host(host, new StandardInput(() => { Interlocked.Increment(ref opened); return new MemoryStream(); }));
        _ = app.CreateClient();

        Assert.DoesNotContain(app.Services.GetServices<IHostedService>(), s => s is StdinStop);
        Assert.Equal(0, opened);
        Assert.False(app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public void True_is_read_with_case_and_spaces_ignored() =>
        Assert.True(StdinStopSetting.Parse(" True "));

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("on")]
    [InlineData("wombat")]
    public void A_value_outside_true_and_false_is_refused(string value) =>
        Assert.Null(StdinStopSetting.Parse(value));

    [Fact]
    public void A_bad_value_stops_start_up_with_a_fixed_error_naming_the_setting_and_never_the_value()
    {
        using var app = new LoggedApp(true, ("STOP_WHEN_STDIN_CLOSES", "wombat wombat"));

        Assert.ThrowsAny<Exception>(() => app.Client());

        var errors = app.Logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.Equal("STOP_WHEN_STDIN_CLOSES must be true or false; start-up stopped", errors[^2].Text);
        Assert.StartsWith("The app stopped with an error.", errors[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(app.Logs.Records, r => (r.Formatted + r.Json).Contains("wombat", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_service_stops_the_app_at_end_of_stream_and_not_before()
    {
        using var pipe = new Pipe();
        var lifetime = new RecordingLifetime();
        using var service = new StdinStop(new StandardInput(() => pipe.Reader), lifetime, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);

        await service.StartAsync(CancellationToken.None);
        pipe.Writer.WriteByte(1);
        pipe.Writer.Flush();
        await Task.Delay(200);
        Assert.False(lifetime.Stopped.IsCompleted);

        pipe.Writer.Dispose();
        await lifetime.Stopped.WaitAsync(TimeSpan.FromSeconds(30));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_stop_for_another_reason_does_not_wait_for_a_read_that_never_ends_and_does_not_stop_the_app_again()
    {
        using var pipe = new Pipe(); // the writer stays open: the read never ends
        var lifetime = new RecordingLifetime();
        using var service = new StdinStop(new StandardInput(() => pipe.Reader), lifetime, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        await service.StartAsync(CancellationToken.None);

        await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(lifetime.Stopped.IsCompleted);
    }

    private sealed class RecordingLifetime : IHostApplicationLifetime
    {
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Stopped => _stopped.Task;
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => _stopped.TrySetResult();
    }
}
