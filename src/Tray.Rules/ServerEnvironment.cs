using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Budgeting.Tray.Rules;

/// <summary>The two files of a password reset, given to the server only for the start that applies it.</summary>
public sealed record ResetPaths(string RequestFile, string OutcomeFile);

/// <summary>
/// The whole environment the server starts with (docs/SPEC.md 4.34 "The server's environment"): what Windows needs to run
/// a program and the server's own list, nothing inherited, so nothing in the person's environment can bind the server
/// elsewhere or override it.
/// </summary>
public static class ServerEnvironment
{
    /// <summary>The variables Windows needs to run a program, copied when the tray has them.</summary>
    public static readonly IReadOnlyList<string> FromWindows = ["SystemRoot", "windir", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA"];

    /// <summary>The variable naming the update event (<see cref="InstallIds.UpdateEventName"/>) the server signals for Install.</summary>
    public const string UpdateEventVariable = "UPDATE_INSTALL_EVENT";

    /// <summary>The variable naming the update check event (<see cref="InstallIds.UpdateCheckEventName"/>) the server signals for Check for updates.</summary>
    public const string CheckEventVariable = "UPDATE_CHECK_EVENT";

    /// <summary>
    /// The variable holding this start's health proof (<see cref="ServerHealth"/>): the server echoes it on
    /// <c>/api/health</c>, and the tray takes an answer as its server's only when it carries it (docs/SPEC.md 4.34).
    /// </summary>
    public const string HealthProofVariable = "HEALTH_PROOF";

    /// <summary>
    /// The server's environment for a data folder and port. <paramref name="windowsVariable"/> is asked only for
    /// <see cref="FromWindows"/>; an empty or missing answer leaves that variable out. <paramref name="updateEvent"/>, when
    /// given, is the event the server signals to ask the tray to Restart to update (docs/SPEC.md 4.36); <paramref name="checkEvent"/>,
    /// the one it signals to ask the tray to check for updates. <paramref name="healthProof"/> is this start's
    /// <see cref="ServerHealth.NewProof"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> For(string dataFolder, int port, Func<string, string?> windowsVariable,
        ResetPaths? reset, string healthProof, string? updateEvent = null, string? checkEvent = null)
    {
        if (!Path.IsPathFullyQualified(dataFolder))
            throw new ArgumentException("The data folder must be a full path.", nameof(dataFolder));
        if (port is < DesktopSettingsFile.LowestPort or > DesktopSettingsFile.HighestPort)
            throw new ArgumentOutOfRangeException(nameof(port));
        if (!ServerHealth.IsProof(healthProof))
            throw new ArgumentException("A health proof is 32 lowercase hex characters.", nameof(healthProof));

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in FromWindows)
            if (windowsVariable(name) is { Length: > 0 } value) env[name] = value;

        env["DB_PROVIDER"] = "sqlite";
        // The builder quotes the path only when it must, so a plain path reads exactly "Data Source=<path>".
        env["DB_SQLITE"] = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dataFolder, "budget.db") }.ToString();
        env["DATA_DIR"] = Path.Combine(dataFolder, "config");
        env["ASPNETCORE_URLS"] = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        // 127.0.0.1 only: the server listens on IPv4 alone, so another account could hold [::1] at the same port, where
        // localhost may lead.
        env["AllowedHosts"] = "127.0.0.1";
        env["TRUSTED_PROXIES"] = "none";
        env["INSTALL_KIND"] = "windows";
        env["STOP_WHEN_STDIN_CLOSES"] = "true";
        env[HealthProofVariable] = healthProof;
        if (updateEvent is { Length: > 0 }) env[UpdateEventVariable] = updateEvent;
        if (checkEvent is { Length: > 0 }) env[CheckEventVariable] = checkEvent;
        if (reset is not null)
        {
            env["AUTH_RESET_ADMIN_PASSWORD_FILE"] = reset.RequestFile;
            env["AUTH_RESET_OUTCOME_FILE"] = reset.OutcomeFile;
        }
        return env;
    }
}
