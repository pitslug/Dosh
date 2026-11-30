using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace Budgeting.Api.Logging;

/// <summary>
/// <c>LOG_FORMAT=json</c> (docs/SPEC.md 6.1): one JSON object per line with <c>time</c>, <c>level</c>, <c>area</c>,
/// <c>message</c>, each named value as its own field, and <c>exception</c> as its type and stack. Written here rather
/// than by the framework's JSON formatter, which writes an exception's message.
/// </summary>
public sealed class JsonLogFormatter(TimeProvider time) : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "app-json";

    // Relaxed escaping: a log line is read by people and log tools, never put into a page.
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "time", "level", "area", "message", "exception" };

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var line = LogLine.From(logEntry);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            json.WriteStartObject();
            json.WriteString("time", time.GetLocalNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture));
            json.WriteString("level", line.Level);
            json.WriteString("area", line.Area);
            json.WriteString("message", line.Message);
            foreach (var (key, value) in line.Values)
            {
                if (Reserved.Contains(key)) continue;
                switch (value)
                {
                    case int i: json.WriteNumber(key, i); break;
                    case long l: json.WriteNumber(key, l); break;
                    case bool b: json.WriteBoolean(key, b); break;
                    default: json.WriteString(key, LogLine.Text(value)); break;
                }
            }
            if (logEntry.Exception is not null)
            {
                var chain = LogLine.Chain(logEntry.Exception).ToList();
                json.WriteStartObject("exception");
                json.WriteString("type", chain[0].Type);
                var stack = new StringBuilder(chain[0].Stack);
                foreach (var (type, inner) in chain.Skip(1)) stack.Append("\n---> ").Append(type).Append('\n').Append(inner);
                json.WriteString("stackTrace", stack.ToString());
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }
        // The relaxed encoder leaves U+0085, U+2028 and U+2029 raw. Unindented JSON holds such a character only inside a
        // string, where \uXXXX means the same, so escaping the whole line keeps it one physical line.
        textWriter.Write(LogLine.Escape(Encoding.UTF8.GetString(buffer.ToArray())));
        textWriter.Write(Environment.NewLine);
    }
}
