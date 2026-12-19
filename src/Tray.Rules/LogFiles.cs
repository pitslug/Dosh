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
