using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Logging;

/// <summary>One log call as the app made it: its level, category, structured values and exception.</summary>
public sealed record LogRecord(LogLevel Level, string Category, string Text, IReadOnlyDictionary<string, object?> Values, Exception? Exception)
{
    public object? this[string key] => Values.TryGetValue(key, out var v) ? v : null;

    /// <summary>The line the app's own text formatter writes for this record.</summary>
    public string Formatted { get; init; } = "";

    /// <summary>The line the app's own JSON formatter writes for this record.</summary>
    public string Json { get; init; } = "";
}

/// <summary>
/// Captures every log call that passes the app's own level rules. Unlike <c>LogCapture</c> it adds no rule of its own,
/// so what it sees is what the console would see at the configured <c>LOG_LEVEL</c>. Each record is also run through
/// <see cref="TextLogFormatter"/>, so tests can check the written line.
/// </summary>
public sealed class RecordingLogs : ILoggerProvider
{
    private static readonly TextLogFormatter Formatter = new(TimeProvider.System);
    private static readonly JsonLogFormatter JsonFormatter = new(TimeProvider.System);

    public ConcurrentQueue<LogRecord> Records { get; } = new();

    /// <summary>Every formatted line, the full exception text of every record, and every value, as one string.</summary>
    public string Everything => string.Join("\n", Records.Select(r =>
        $"{r.Formatted}\n{r.Text}\n{r.Exception}\n{string.Join(" ", r.Values.Select(v => $"{v.Key}={v.Value}"))}"));

    public IEnumerable<LogRecord> Where(string textStart) => Records.Where(r => r.Text.StartsWith(textStart, StringComparison.Ordinal));

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private sealed class Logger(RecordingLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IReadOnlyList<KeyValuePair<string, object?>> list
                ? list.Where(p => p.Key != "{OriginalFormat}").GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value)
                : new Dictionary<string, object?>();
            var entry = new LogEntry<TState>(logLevel, category, eventId, state, exception, formatter);
            var text = new StringWriter();
            Formatter.Write(entry, null, text);
            var json = new StringWriter();
            JsonFormatter.Write(entry, null, json);
            owner.Records.Enqueue(new LogRecord(logLevel, category, formatter(state, null), values, exception) { Formatted = text.ToString(), Json = json.ToString() });
        }
    }
}

/// <summary>A test host whose log lines are recorded under the app's own level rules, with any extra settings.</summary>
public sealed class LoggedApp : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    public LoggedApp(bool testAuth = true, params (string Key, string Value)[] settings)
    {
        Host = new TestHost { UseTestAuth = testAuth };
        foreach (var (key, value) in settings) Host.Settings[key] = value;
        _factory = Host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(Logs)));
    }

    public TestHost Host { get; }
    public RecordingLogs Logs { get; } = new();
    public IServiceProvider Services => _factory.Services;

    public HttpClient Client(bool cookies = false) =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = cookies });

    public void Dispose()
    {
        _factory.Dispose();
        Host.Dispose();
    }
}

internal sealed class FixedLocalClock(DateTimeOffset utc, TimeZoneInfo zone) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utc;
    public override TimeZoneInfo LocalTimeZone => zone;
}

internal static class ProblemBody
{
    public static async Task<JsonElement> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
