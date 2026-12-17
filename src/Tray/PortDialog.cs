using System.Globalization;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>What the person chose when the port was taken.</summary>
internal enum PortChoice { Closed, Retry, UseAnotherPort }

/// <summary>
/// "Another program is using port &lt;n&gt;." with Retry, Use another port and Open logs folder (docs/SPEC.md 4.34 "Port").
/// Open logs folder leaves the question open.
/// </summary>
internal static class PortDialog
{
    public static PortChoice Ask(string displayName, int port, Action openLogsFolder)
    {
        var text = string.Format(CultureInfo.InvariantCulture, TrayWords.PortTaken, port);
        return Question.Ask(displayName, text, [TrayWords.Retry, TrayWords.UseAnotherPort, TrayWords.OpenLogsFolder],
            stayOpen: 2, onStayOpen: openLogsFolder) switch
        {
            0 => PortChoice.Retry,
            1 => PortChoice.UseAnotherPort,
            _ => PortChoice.Closed,
        };
    }
}
