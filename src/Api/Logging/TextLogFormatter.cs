using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace Budgeting.Api.Logging;

/// <summary>
/// The default console format (docs/SPEC.md 6.1), one line per entry:
/// <c>Dec 01 07:42:11.305 WRN Request refused method=POST path=/api/... status=409 area=Requests</c>.
/// The time is local (the container's <c>TZ</c>), from the app's <see cref="TimeProvider"/>. An exception adds its type
/// and stack on the following lines, indented, and never its message.
/// </summary>
public sealed class TextLogFormatter(TimeProvider time) : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "app-text";

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var line = LogLine.From(logEntry);
        var text = new StringBuilder(160);
        text.Append(time.GetLocalNow().ToString("MMM dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(line.Level)
            .Append(' ').Append(line.Message);
        foreach (var (key, value) in line.Values) AppendPair(text, key, LogLine.Text(value));
        if (line.Area.Length > 0) AppendPair(text, "area", line.Area);
        text.Append(Environment.NewLine);

        var first = true;
        foreach (var (type, stack) in LogLine.Chain(logEntry.Exception))
        {
            text.Append("    ").Append(first ? "" : "---> ").Append(type).Append(Environment.NewLine);
            first = false;
            if (string.IsNullOrEmpty(stack)) continue;
            foreach (var frame in stack.Split('\n'))
            {
                var trimmed = frame.TrimEnd('\r').Trim();
                if (trimmed.Length > 0) text.Append("       ").Append(trimmed).Append(Environment.NewLine);
            }
        }
        textWriter.Write(text.ToString());
    }

    private static void AppendPair(StringBuilder text, string key, string value)
    {
        text.Append(' ').Append(key).Append('=');
        if (value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || c is '"' or '=' or '\\'))
        {
            text.Append(value);
            return;
        }
        text.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default: text.Append(c); break;
            }
        }
        text.Append('"');
    }
}
