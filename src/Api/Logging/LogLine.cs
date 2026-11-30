using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Logging;

/// <summary>
/// One log entry taken apart for writing (docs/SPEC.md 6.1): its level word, area, message and named values. Shared by the
/// text and JSON formatters, so both write the same thing.
/// <para>
/// The app's own lines (categories under this assembly's root namespace) are written as words plus values: the
/// placeholders are lifted out of the sentence and written as <c>key=value</c> pairs. A framework line keeps its own
/// wording with its values in place. Either way an exception, whether attached or among the values, is written only as
/// its type name and stack: never its message, which can carry budget data.
/// </para>
/// </summary>
internal sealed partial class LogLine
{
    private const string OriginalFormat = "{OriginalFormat}";
    private static readonly string AppPrefix = typeof(LogLine).Namespace!.Split('.')[0] + ".";

    public required string Level { get; init; }
    public required string Area { get; init; }
    public required string Message { get; init; }
    public required IReadOnlyList<KeyValuePair<string, object?>> Values { get; init; }

    public static string LevelWord(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "???",
    };

    public static LogLine From<TState>(in LogEntry<TState> entry)
    {
        var category = entry.Category ?? "";
        var area = category[(category.LastIndexOf('.') + 1)..];
        var state = entry.State as IReadOnlyList<KeyValuePair<string, object?>>;
        var template = state?.FirstOrDefault(p => p.Key == OriginalFormat).Value as string;

        string message;
        List<KeyValuePair<string, object?>> values = [];
        if (state is not null && template is not null && category.StartsWith(AppPrefix, StringComparison.Ordinal))
        {
            message = Tidy(Placeholder().Replace(template.Replace("{{", "\u0001").Replace("}}", "\u0002"), "")).Replace('\u0001', '{').Replace('\u0002', '}');
            foreach (var pair in state)
                if (pair.Key != OriginalFormat && pair.Value is not null) values.Add(new(CamelCase(pair.Key), pair.Value));
        }
        else if (state is not null && template is not null)
        {
            message = Render(template, state);
        }
        else
        {
            // Plain state: the entry's own formatter, without the exception (which some formatters append in full).
            message = entry.Formatter?.Invoke(entry.State, null) ?? "";
        }
        return new LogLine { Level = LevelWord(entry.LogLevel), Area = area, Message = OneLine(message), Values = values };
    }

    /// <summary>A value as written: invariant culture, an exception as its type name, a list joined with commas.</summary>
    public static string Text(object? value) => value switch
    {
        null => "",
        string s => s,
        Exception ex => ex.GetType().FullName ?? ex.GetType().Name,
        bool b => b ? "true" : "false",
        DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable list => string.Join(",", list.Cast<object?>().Select(Text)),
        _ => value.ToString() ?? "",
    };

    /// <summary>The exception's type and stack, then each inner exception's, as lines. Never a message.</summary>
    public static IEnumerable<(string Type, string? Stack)> Chain(Exception? exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
            yield return (ex.GetType().FullName ?? ex.GetType().Name, ex.StackTrace);
    }

    /// <summary>A framework template with each placeholder replaced by its value, in order.</summary>
    private static string Render(string template, IReadOnlyList<KeyValuePair<string, object?>> state)
    {
        var index = 0;
        var text = Placeholder().Replace(template.Replace("{{", "\u0001").Replace("}}", "\u0002"), _ =>
        {
            while (index < state.Count && state[index].Key == OriginalFormat) index++;
            return index < state.Count ? Text(state[index++].Value) : "";
        });
        return text.Replace('\u0001', '{').Replace('\u0002', '}');
    }

    private static string Tidy(string text)
    {
        text = EmptyBrackets().Replace(text, "");
        text = Spaces().Replace(text, " ");
        text = ColonBeforeStop().Replace(text, "$1");
        text = SpaceBeforeStop().Replace(text, "$1");
        return text.Trim().TrimEnd(':').TrimEnd();
    }

    /// <summary>Line breaks become spaces (a framework message may hold SQL over several lines); anything else unsafe is escaped.</summary>
    private static string OneLine(string text) => Escape(text.Contains('\n') || text.Contains('\r')
        ? Spaces().Replace(text.Replace('\r', ' ').Replace('\n', ' '), " ").Trim()
        : text);

    /// <summary>
    /// True for a character that must never reach a log line raw: a control character (a terminal escape, a line break)
    /// or a Unicode line or paragraph separator.
    /// </summary>
    public static bool Unsafe(char c) => char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085';

    /// <summary>Each unsafe character as <c>\uXXXX</c>, so a line stays one physical line whatever a client sent.</summary>
    public static string Escape(string text)
    {
        if (!text.Any(Unsafe)) return text;
        var escaped = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            if (Unsafe(c)) escaped.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            else escaped.Append(c);
        }
        return escaped.ToString();
    }

    private static string CamelCase(string key)
    {
        key = key.TrimStart('@', '$');
        return key.Length == 0 ? key : char.ToLowerInvariant(key[0]) + key[1..];
    }

    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s*:\s*([.,;])", RegexOptions.CultureInvariant)]
    private static partial Regex ColonBeforeStop();

    [GeneratedRegex(@"\s+([.,;:])", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforeStop();
}
