using System.Globalization;
using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules;

/// <summary>
/// The logs in the data folder's <c>logs</c> (docs/SPEC.md 4.34): one file a day for the server's output and one for the
/// tray's own, deleted when older than 14 days.
/// </summary>
public static partial class LogFiles
{
    /// <summary>How many days a log is kept.</summary>
    public const int KeptDays = 14;

    [GeneratedRegex("^(server|tray)-(?<day>[0-9]{8})[.]log\\z", RegexOptions.CultureInvariant)]
    private static partial Regex LogShape();

    /// <summary>The server's log for a local day.</summary>
    public static string ServerLog(DateTime localDay) => "server-" + Day(localDay) + ".log";

    /// <summary>The tray's log for a local day.</summary>
    public static string TrayLog(DateTime localDay) => "tray-" + Day(localDay) + ".log";

    /// <summary>
    /// A line of the server's output as the tray writes it to the server's log (docs/SPEC.md 4.34 "Logs"): the account's
    /// <c>%LOCALAPPDATA%</c> and <c>%USERPROFILE%</c> folders, wherever they appear and in any case, are written by those
    /// names, as the start-up line's <c>StartupSummary.PathForLog</c> does, so a pasted log never carries the account's name.
    /// Only a folder ending at a separator or the end of a name is replaced, never one that is only a prefix of another.
    /// </summary>
    public static string ForLog(string line, Func<string, string?> windowsVariable)
    {
        // The longer first: %LOCALAPPDATA% is inside %USERPROFILE%.
        foreach (var name in new[] { "LOCALAPPDATA", "USERPROFILE" })
        {
            var root = windowsVariable(name)?.Trim().TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(root)) continue;
            line = ReplaceFolder(line, root, "%" + name + "%");
        }
        return line;
    }

    private static string ReplaceFolder(string line, string root, string shown)
    {
        var builder = new System.Text.StringBuilder(line.Length);
        var at = 0;
        while (true)
        {
            var found = line.IndexOf(root, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            var end = found + root.Length;
            // A folder whose name only starts with the account's (C:\Users\Alex2) is another folder.
            if (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] is '_' or '-'))
                builder.Append(line, at, end - at);
            else
                builder.Append(line, at, found - at).Append(shown);
            at = end;
        }
        return builder.Append(line, at, line.Length - at).ToString();
    }

    private static string Day(DateTime day) => day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>Of the given files (names or paths), the logs of either shape whose day is more than 14 days before today.</summary>
    public static IReadOnlyList<string> ToDelete(IEnumerable<string> fileNames, DateTime today)
    {
        var oldestKept = today.Date.AddDays(-KeptDays);
        return fileNames
            .Where(f => LogShape().Match(Path.GetFileName(f)) is { Success: true } m
                && DateTime.TryParseExact(m.Groups["day"].Value, "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day)
                && day < oldestKept)
            .ToList();
    }
}
